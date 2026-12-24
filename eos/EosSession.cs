using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Lobby;
using Epic.OnlineServices.P2P;
using Epic.OnlineServices.Platform;

namespace CoopPlay
{
    // Only session-scoped fingerprints and local indices cross the pipe.
    internal sealed class EosSession : IDisposable
    {
        const string ChannelName = "CoopPlay9";
        const string DuplicatePlayer = "This Windows account is already in this lobby. For two games on one PC, use LAN / Direct with 127.0.0.1.";
        readonly SocketId socket = new SocketId { SocketName = ChannelName };
        readonly List<ProductUserId> peers = new List<ProductUserId>();
        readonly HashSet<ProductUserId> members = new HashSet<ProductUserId>();
        readonly HashSet<ProductUserId> pending = new HashSet<ProductUserId>();
        readonly HashSet<int> closed = new HashSet<int>();
        readonly byte[] buffer = new byte[P2PInterface.MAX_PACKET_SIZE];
        PlatformInterface platform;
        ConnectInterface connect;
        LobbyInterface lobby;
        P2PInterface p2p;
        ProductUserId me, owner;
        Mutex lobbySeat;
        SocketId source;
        string code, error;
        bool initialized, host, joined, closing, dirty, forced;
        ulong expiration, requests, closures, established, changes;

        static void Require(Result result, string action)
        {
            if (result != Result.Success) throw new IOException(action + " (" + result + ").");
        }

        void CheckRelay()
        {
            forced = false;
            var get = new GetRelayControlOptions();
            Require(p2p.GetRelayControl(ref get, out var mode), "Read relay policy");
            if (mode != RelayControl.ForceRelays) throw new IOException("Forced relay unavailable.");
            forced = true;
        }

        public void Open(BinaryReader reader, bool check)
        {
            host = reader.ReadBoolean();
            code = reader.ReadString();
            var options = new Options {
                ProductId = reader.ReadString(), SandboxId = reader.ReadString(), DeploymentId = reader.ReadString(),
                ClientCredentials = new ClientCredentials { ClientId = reader.ReadString(), ClientSecret = reader.ReadString() },
                Flags = PlatformFlags.DisableOverlay
            };
            // EOS Device ID follows the Windows user across game copies. Hold a
            // named handle from before login until EOS has finished leaving.
            if (OperatingSystem.IsWindows())
            {
                using var user = WindowsIdentity.GetCurrent();
                var key = Encoding.UTF8.GetBytes($"{user.User.Value}/{options.DeploymentId}/{code}");
                string name = "CoopPlay.Lobby." + Convert.ToHexString(SHA256.HashData(key));
                lobbySeat = new Mutex(false, name, new NamedWaitHandleOptions { CurrentSessionOnly = false }, out bool first);
                if (!first) throw new IOException(DuplicatePlayer);
            }
            var init = new InitializeOptions { ProductName = "CoopPlay", ProductVersion = BuildVersion.Number };
            Require(PlatformInterface.Initialize(ref init), "Initialize EOS");
            initialized = true;
            platform = PlatformInterface.Create(ref options) ??
                throw new IOException("Online service failed to start. Reinstall CoopPlayEOS from the Windows ZIP.");
            p2p = platform.GetP2PInterface() ?? throw new IOException("EOS P2P unavailable.");
            lobby = platform.GetLobbyInterface() ?? throw new IOException("EOS lobbies unavailable.");
            connect = platform.GetConnectInterface() ?? throw new IOException("EOS Connect unavailable.");

            var policy = new SetRelayControlOptions { RelayControl = RelayControl.ForceRelays };
            Require(p2p.SetRelayControl(ref policy), "Force relays");
            CheckRelay();
            var limits = new SetPacketQueueSizeOptions {
                IncomingPacketQueueMaxSizeBytes = 4194304, OutgoingPacketQueueMaxSizeBytes = 4194304
            };
            Require(p2p.SetPacketQueueSize(ref limits), "Set relay queue size");
            if (check) return; // Offline preflight ends before identity creation or any platform tick.

            var auth = new AddNotifyAuthExpirationOptions();
            expiration = connect.AddNotifyAuthExpiration(ref auth, null, (ref AuthExpirationCallbackInfo info) => {
                if (!closing && info.LocalUserId == me) Login();
            });
            if (expiration == 0) throw new IOException("Connect notifications unavailable.");
            var device = new CreateDeviceIdOptions { DeviceModel = "Desktop" };
            connect.CreateDeviceId(ref device, null, (ref CreateDeviceIdCallbackInfo info) => {
                if (info.ResultCode == Result.Success || info.ResultCode == Result.DuplicateNotAllowed) Login();
                else error = "Device identity failed (" + info.ResultCode + ").";
            });
        }

        void Login()
        {
            var options = new LoginOptions {
                Credentials = new Credentials { Type = ExternalCredentialType.DeviceidAccessToken },
                UserLoginInfo = new UserLoginInfo { DisplayName = "Operator" }
            };
            connect.Login(ref options, null, (ref LoginCallbackInfo info) => {
                if (info.ResultCode == Result.Success) Enter(info.LocalUserId);
                else if (info.ResultCode == Result.InvalidUser && info.ContinuanceToken != null && me == null)
                {
                    var create = new CreateUserOptions { ContinuanceToken = info.ContinuanceToken };
                    connect.CreateUser(ref create, null, (ref CreateUserCallbackInfo user) => {
                        if (user.ResultCode == Result.Success) Enter(user.LocalUserId);
                        else error = "Create Connect user failed (" + user.ResultCode + ").";
                    });
                }
                else error = "Connect login failed (" + info.ResultCode + ").";
            });
        }

        void Enter(ProductUserId user)
        {
            if (closing) return;
            if (me != null)
            {
                if (user != me) error = "EOS identity changed.";
                return;
            }
            me = user;
            var request = new AddNotifyPeerConnectionRequestOptions { LocalUserId = me, SocketId = socket };
            requests = p2p.AddNotifyPeerConnectionRequest(ref request, null, (ref OnIncomingConnectionRequestInfo info) => {
                if (pending.Count < 4 && info.SocketId?.SocketName == ChannelName) pending.Add(info.RemoteUserId);
            });
            var end = new AddNotifyPeerConnectionClosedOptions { LocalUserId = me, SocketId = socket };
            closures = p2p.AddNotifyPeerConnectionClosed(ref end, null, (ref OnRemoteConnectionClosedInfo info) => {
                Disconnect(info.RemoteUserId);
            });
            var start = new AddNotifyPeerConnectionEstablishedOptions { LocalUserId = me, SocketId = socket };
            established = p2p.AddNotifyPeerConnectionEstablished(ref start, null, (ref OnPeerConnectionEstablishedInfo info) => {
                if (info.NetworkType != NetworkConnectionType.RelayedConnection)
                {
                    forced = false;
                    error = "Non-relayed connection rejected.";
                }
            });
            var change = new AddNotifyLobbyMemberStatusReceivedOptions();
            changes = lobby.AddNotifyLobbyMemberStatusReceived(ref change, null, (ref LobbyMemberStatusReceivedCallbackInfo info) => {
                dirty = true;
                if (info.CurrentStatus == LobbyMemberStatus.Closed ||
                    (info.TargetUserId == me && info.CurrentStatus != LobbyMemberStatus.Joined &&
                        info.CurrentStatus != LobbyMemberStatus.Promoted)) error = "EOS lobby closed.";
            });
            if (requests == 0 || closures == 0 || established == 0 || changes == 0)
            {
                error = "EOS notifications unavailable.";
                return;
            }

            if (host)
            {
                var options = new CreateLobbyOptions {
                    LocalUserId = me, LobbyId = code, BucketId = ChannelName, MaxLobbyMembers = 4,
                    PermissionLevel = LobbyPermissionLevel.Joinviapresence,
                    DisableHostMigration = false, EnableJoinById = true
                };
                lobby.CreateLobby(ref options, null, (ref CreateLobbyCallbackInfo info) => Joined(info.ResultCode));
            }
            else
            {
                var options = new JoinLobbyByIdOptions { LocalUserId = me, LobbyId = code };
                lobby.JoinLobbyById(ref options, null, (ref JoinLobbyByIdCallbackInfo info) => Joined(info.ResultCode));
            }
        }

        void Joined(Result result)
        {
            if (result != Result.Success) error = (host ? "Create" : "Join") + " lobby failed (" + result + ").";
            else joined = dirty = true;
        }

        void RefreshMembers()
        {
            var copy = new CopyLobbyDetailsHandleOptions { LocalUserId = me, LobbyId = code };
            Require(lobby.CopyLobbyDetailsHandle(ref copy, out var details), "Read lobby");
            try
            {
                var getOwner = new LobbyDetailsGetLobbyOwnerOptions();
                var current = details.GetLobbyOwner(ref getOwner);
                if (owner == null && !host && current == me)
                {
                    // An older host may not hold the local guard. Leaving as
                    // its identity would remove the host from the lobby.
                    joined = false;
                    throw new IOException(DuplicatePlayer);
                }
                var count = new LobbyDetailsGetMemberCountOptions();
                uint total = details.GetMemberCount(ref count);
                var next = new HashSet<ProductUserId>();
                for (uint i = 0; i < total && i < 4; i++)
                {
                    var at = new LobbyDetailsGetMemberByIndexOptions { MemberIndex = i };
                    next.Add(details.GetMemberByIndex(ref at));
                }
                if (current == null || (owner == null && host && current != me) ||
                    !next.Contains(me) || !next.Contains(current) || next.Contains(null) || next.Count != total)
                    throw new IOException("Lobby membership changed.");
                owner = current;
                host = current == me;
                membershipChanged = true;
                foreach (var previous in members)
                    if (!next.Contains(previous)) Disconnect(previous);
                members.Clear();
                members.UnionWith(next);
                foreach (var member in members)
                    if (!peers.Contains(member)) peers.Add(member);
                dirty = false;
            }
            finally { details.Release(); }
        }

        bool membershipChanged;

        public void WriteMembers(BinaryWriter writer)
        {
            writer.Write(membershipChanged);
            if (!membershipChanged) return;
            membershipChanged = false;
            writer.Write(peers.IndexOf(me) + 1);
            writer.Write(members.Count);
            foreach (var member in members)
            {
                string identity = member.ToString();
                if (string.IsNullOrEmpty(identity)) throw new IOException("Missing EOS identity.");
                var bytes = Encoding.UTF8.GetBytes(code + "/" + identity);
                writer.Write(peers.IndexOf(member) + 1);
                writer.Write(Convert.ToBase64String(SHA256.HashData(bytes)));
            }
        }

        bool Allowed(ProductUserId peer) => peer != me && members.Contains(peer) && (host || peer == owner);

        void Disconnect(ProductUserId peer)
        {
            int index = peers.IndexOf(peer);
            if (index >= 0) closed.Add(index + 1);
        }

        public int Poll(List<EosPipe> output)
        {
            CheckRelay();
            platform.Tick();
            if (error != null) throw new IOException(error);
            CheckRelay();
            if (!joined) return 0;
            if (dirty || pending.Count != 0) RefreshMembers();
            foreach (var peer in pending)
            {
                if (!Allowed(peer)) continue;
                var accept = new AcceptConnectionOptions { LocalUserId = me, RemoteUserId = peer, SocketId = socket };
                if (p2p.AcceptConnection(ref accept) != Result.Success) Disconnect(peer);
            }
            pending.Clear();
            foreach (var id in closed) output.Add(new EosPipe(id, Array.Empty<byte>()));
            closed.Clear();
            var receive = new ReceivePacketOptions { LocalUserId = me, MaxDataSizeBytes = (uint)buffer.Length };
            for (int i = output.Count; i < EosPipe.Batch; i++)
            {
                ProductUserId peer = null;
                var result = p2p.ReceivePacket(ref receive, ref peer, ref source, out byte channel, buffer, out uint size);
                if (result == Result.NotFound) break;
                Require(result, "Receive relay packet");
                if (!Allowed(peer) || channel != 0 || source.SocketName != ChannelName || size == 0 || size > EosPipe.PacketSize) continue;
                output.Add(new EosPipe(peers.IndexOf(peer) + 1, buffer.AsSpan(0, (int)size).ToArray()));
            }
            return peers.IndexOf(owner) + 1;
        }

        public bool Send(EosPipe message)
        {
            if (message.Peer > peers.Count) throw new IOException("Invalid EOS peer.");
            var peer = peers[message.Peer - 1];
            if (message.Data.Length == 0)
            {
                var close = new CloseConnectionOptions { LocalUserId = me, RemoteUserId = peer, SocketId = socket };
                p2p.CloseConnection(ref close);
                return true;
            }
            if (!Allowed(peer) || closed.Contains(message.Peer)) return true;
            CheckRelay();
            var send = new SendPacketOptions {
                LocalUserId = me, RemoteUserId = peer, SocketId = socket, Channel = 0,
                AllowDelayedDelivery = true, Reliability = PacketReliability.ReliableOrdered, Data = message.Data
            };
            var result = p2p.SendPacket(ref send);
            if (result == Result.LimitExceeded) return false;
            if (result != Result.Success) Disconnect(peer);
            return true;
        }

        public void Dispose()
        {
            closing = true;
            if (requests != 0) p2p.RemoveNotifyPeerConnectionRequest(requests);
            if (closures != 0) p2p.RemoveNotifyPeerConnectionClosed(closures);
            if (established != 0) p2p.RemoveNotifyPeerConnectionEstablished(established);
            if (changes != 0) lobby.RemoveNotifyLobbyMemberStatusReceived(changes);
            if (expiration != 0) connect.RemoveNotifyAuthExpiration(expiration);
            if (joined && forced)
            {
                bool done = false;
                var leave = new LeaveLobbyOptions { LocalUserId = me, LobbyId = code };
                lobby.LeaveLobby(ref leave, null, (ref LeaveLobbyCallbackInfo info) => done = true);
                for (int i = 0; !done && i < 100; i++) { platform.Tick(); Thread.Sleep(10); }
            }
            platform?.Release();
            if (initialized) PlatformInterface.Shutdown();
            lobbySeat?.Dispose();
        }
    }
}
