// Single Unity main-thread session. EOS owns the PUID handles. No native
// pointer is serialized, and no managed callback outlives the Mono domain.
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <eos_sdk.h>
#include <eos_connect.h>
#include <eos_lobby.h>
#include <eos_p2p.h>

#ifdef _WIN32
#define API __declspec(dllexport)
#else
#define API __attribute__((visibility("default")))
#endif

static struct {
    EOS_HPlatform platform;
    EOS_HConnect connect;
    EOS_HLobby lobby;
    EOS_HP2P p2p;
    EOS_P2P_SocketId socket;
    EOS_ProductUserId me, owner, members[4], closed[4], pending[4];
    EOS_NotificationId requests, closures, expiration;
    int host, joined, ready, failed, closing;
    char id[32];
} game;
static char error[160];
static int initialized;

API const char *CoopError(void) { return error; }

static void fail(const char *where, EOS_EResult result)
{
    snprintf(error, sizeof(error), "%s (%s)", where, EOS_EResult_ToString(result));
    game.failed = 1;
}

static int forced(void)
{
    EOS_ERelayControl mode = EOS_RC_NoRelays;
    EOS_P2P_GetRelayControlOptions get = { EOS_P2P_GETRELAYCONTROL_API_LATEST };
    return EOS_P2P_GetRelayControl(game.p2p, &get, &mode) == EOS_Success && mode == EOS_RC_ForceRelays;
}

static int allowed(EOS_ProductUserId peer)
{
    if (!game.ready || game.failed || !peer || peer == game.me) return 0;
    if (!game.host) return peer == game.owner;
    for (int i = 0; i < 4; ++i) if (game.members[i] == peer) return 1;
    return 0;
}

static void remember(EOS_ProductUserId *list, EOS_ProductUserId peer)
{
    for (int i = 0; i < 4; ++i) {
        if (list[i] == peer) return;
        if (!list[i]) { list[i] = peer; return; }
    }
}

static void EOS_CALL request(const EOS_P2P_OnIncomingConnectionRequestInfo *info)
{
    if (!game.closing && info->SocketId && !strcmp(info->SocketId->SocketName, game.socket.SocketName))
        remember(game.pending, info->RemoteUserId);
}

static void EOS_CALL closed(const EOS_P2P_OnRemoteConnectionClosedInfo *info)
{
    if (!game.closing) remember(game.closed, info->RemoteUserId);
}

static void members(void)
{
    EOS_Lobby_CopyLobbyDetailsHandleOptions copy = { EOS_LOBBY_COPYLOBBYDETAILSHANDLE_API_LATEST };
    copy.LobbyId = game.id;
    copy.LocalUserId = game.me;
    EOS_HLobbyDetails details = NULL;
    EOS_EResult result = EOS_Lobby_CopyLobbyDetailsHandle(game.lobby, &copy, &details);
    if (result != EOS_Success) { fail("Lobby unavailable", result); return; }

    EOS_LobbyDetails_GetLobbyOwnerOptions owner = { EOS_LOBBYDETAILS_GETLOBBYOWNER_API_LATEST };
    EOS_ProductUserId current = EOS_LobbyDetails_GetLobbyOwner(details, &owner);
    EOS_LobbyDetails_GetMemberCountOptions count = { EOS_LOBBYDETAILS_GETMEMBERCOUNT_API_LATEST };
    uint32_t n = EOS_LobbyDetails_GetMemberCount(details, &count);
    int local = 0;
    memset(game.members, 0, sizeof(game.members));
    for (uint32_t i = 0; i < n && i < 4; ++i) {
        EOS_LobbyDetails_GetMemberByIndexOptions at = { EOS_LOBBYDETAILS_GETMEMBERBYINDEX_API_LATEST };
        at.MemberIndex = i;
        game.members[i] = EOS_LobbyDetails_GetMemberByIndex(details, &at);
        if (game.members[i] == game.me) local = 1;
    }
    EOS_LobbyDetails_Release(details);
    if (!game.ready && !game.host && current == game.me) {
        // This join reused the host's device identity. Never leave on its behalf.
        game.joined = 0;
        fail("Already in this lobby. On one computer use LAN / Direct with 127.0.0.1", EOS_AccessDenied);
        return;
    }
    if (!local || n > 4 || !current || (game.owner && current != game.owner) ||
        (current == game.me) != game.host) {
        fail("Lobby membership changed", EOS_AccessDenied);
        return;
    }
    game.owner = current;
    game.ready = 1;
}

static void EOS_CALL created(const EOS_Lobby_CreateLobbyCallbackInfo *info)
{
    if (info->ResultCode != EOS_Success) fail("Create lobby", info->ResultCode);
    else game.joined = 1;
}

static void EOS_CALL joined(const EOS_Lobby_JoinLobbyByIdCallbackInfo *info)
{
    if (info->ResultCode != EOS_Success) fail("Join lobby", info->ResultCode);
    else game.joined = 1;
}

static void enter(EOS_ProductUserId user)
{
    if (game.closing) return;
    if (game.me) {
        if (game.me != user) fail("Identity changed", EOS_AccessDenied);
        return; // Token refresh
    }
    game.me = user;
    EOS_P2P_AddNotifyPeerConnectionRequestOptions req = { EOS_P2P_ADDNOTIFYPEERCONNECTIONREQUEST_API_LATEST };
    req.LocalUserId = user;
    req.SocketId = &game.socket;
    game.requests = EOS_P2P_AddNotifyPeerConnectionRequest(game.p2p, &req, NULL, request);
    EOS_P2P_AddNotifyPeerConnectionClosedOptions end = { EOS_P2P_ADDNOTIFYPEERCONNECTIONCLOSED_API_LATEST };
    end.LocalUserId = user;
    end.SocketId = &game.socket;
    game.closures = EOS_P2P_AddNotifyPeerConnectionClosed(game.p2p, &end, NULL, closed);
    if (!game.requests || !game.closures) { fail("Relay notifications", EOS_UnexpectedError); return; }

    if (game.host) {
        EOS_Lobby_CreateLobbyOptions options = { EOS_LOBBY_CREATELOBBY_API_LATEST };
        options.LocalUserId = user;
        options.MaxLobbyMembers = 4;
        options.LobbyId = game.id;
        options.BucketId = "CoopPlay9";
        options.bDisableHostMigration = EOS_TRUE;
        options.bEnableJoinById = EOS_TRUE;
        options.PermissionLevel = EOS_LPL_JOINVIAPRESENCE;
        EOS_Lobby_CreateLobby(game.lobby, &options, NULL, created);
    } else {
        EOS_Lobby_JoinLobbyByIdOptions options = { EOS_LOBBY_JOINLOBBYBYID_API_LATEST };
        options.LocalUserId = user;
        options.LobbyId = game.id;
        EOS_Lobby_JoinLobbyById(game.lobby, &options, NULL, joined);
    }
}

static void EOS_CALL newUser(const EOS_Connect_CreateUserCallbackInfo *info)
{
    if (info->ResultCode == EOS_Success) enter(info->LocalUserId);
    else fail("Create Connect user", info->ResultCode);
}

static void EOS_CALL loggedIn(const EOS_Connect_LoginCallbackInfo *info)
{
    if (game.closing) return;
    if (info->ResultCode == EOS_Success) enter(info->LocalUserId);
    else if (info->ResultCode == EOS_InvalidUser && info->ContinuanceToken && !game.me) {
        EOS_Connect_CreateUserOptions create = { EOS_CONNECT_CREATEUSER_API_LATEST };
        create.ContinuanceToken = info->ContinuanceToken;
        EOS_Connect_CreateUser(game.connect, &create, NULL, newUser);
    } else fail("Connect login", info->ResultCode);
}

static void login(void)
{
    EOS_Connect_Credentials credentials = { EOS_CONNECT_CREDENTIALS_API_LATEST };
    credentials.Type = EOS_ECT_DEVICEID_ACCESS_TOKEN;
    EOS_Connect_UserLoginInfo user = { EOS_CONNECT_USERLOGININFO_API_LATEST };
    user.DisplayName = "Operator";
    EOS_Connect_LoginOptions options = { EOS_CONNECT_LOGIN_API_LATEST };
    options.Credentials = &credentials;
    options.UserLoginInfo = &user;
    EOS_Connect_Login(game.connect, &options, NULL, loggedIn);
}

static void EOS_CALL refresh(const EOS_Connect_AuthExpirationCallbackInfo *info)
{
    if (!game.closing && info->LocalUserId == game.me) login();
}

static void EOS_CALL device(const EOS_Connect_CreateDeviceIdCallbackInfo *info)
{
    if (game.closing) return;
    if (info->ResultCode == EOS_Success || info->ResultCode == EOS_DuplicateNotAllowed) login();
    else fail("Device identity", info->ResultCode);
}

static void EOS_CALL left(const EOS_Lobby_LeaveLobbyCallbackInfo *info) { (void)info; }
static void EOS_CALL destroyed(const EOS_Lobby_DestroyLobbyCallbackInfo *info) { (void)info; }

API void CoopRelease(void)
{
    if (!game.platform) return;
    game.closing = 1;
    if (game.requests) EOS_P2P_RemoveNotifyPeerConnectionRequest(game.p2p, game.requests);
    if (game.closures) EOS_P2P_RemoveNotifyPeerConnectionClosed(game.p2p, game.closures);
    if (game.expiration) EOS_Connect_RemoveNotifyAuthExpiration(game.connect, game.expiration);
    if (game.joined && game.host) {
        EOS_Lobby_DestroyLobbyOptions options = { EOS_LOBBY_DESTROYLOBBY_API_LATEST };
        options.LocalUserId = game.me;
        options.LobbyId = game.id;
        EOS_Lobby_DestroyLobby(game.lobby, &options, NULL, destroyed);
    } else if (game.joined) {
        EOS_Lobby_LeaveLobbyOptions options = { EOS_LOBBY_LEAVELOBBY_API_LATEST };
        options.LocalUserId = game.me;
        options.LobbyId = game.id;
        EOS_Lobby_LeaveLobby(game.lobby, &options, NULL, left);
    }
    EOS_Platform_Tick(game.platform);
    EOS_Platform_Release(game.platform);
    memset(&game, 0, sizeof(game));
}

API int CoopOpen(int host, const char *code, const char *product, const char *sandbox,
                 const char *deployment, const char *client, const char *secret)
{
    if (game.platform || strlen(code) != 20) return 0;
    if (!initialized) {
        EOS_InitializeOptions init = { EOS_INITIALIZE_API_LATEST };
        init.ProductName = "CoopPlay";
        init.ProductVersion = COOPPLAY_VERSION;
        EOS_EResult result = EOS_Initialize(&init);
        if (result != EOS_Success && result != EOS_AlreadyConfigured) {
            fail("SDK initialization", result);
            return 0;
        }
        initialized = 1;
    }
    memset(&game, 0, sizeof(game));
    game.host = host;
    snprintf(game.id, sizeof(game.id), "%s", code);
    game.socket.ApiVersion = EOS_P2P_SOCKETID_API_LATEST;
    snprintf(game.socket.SocketName, sizeof(game.socket.SocketName), "CoopPlay9");
    EOS_Platform_Options options = { EOS_PLATFORM_OPTIONS_API_LATEST };
    options.ProductId = product;
    options.SandboxId = sandbox;
    options.DeploymentId = deployment;
    options.ClientCredentials.ClientId = client;
    options.ClientCredentials.ClientSecret = secret;
    options.Flags = EOS_PF_DISABLE_OVERLAY;
    game.platform = EOS_Platform_Create(&options);
    if (!game.platform) { fail("Check EOS product configuration", EOS_InvalidParameters); return 0; }
    game.p2p = EOS_Platform_GetP2PInterface(game.platform);
    game.connect = EOS_Platform_GetConnectInterface(game.platform);
    game.lobby = EOS_Platform_GetLobbyInterface(game.platform);

    // Force and read back before ticking the platform, logging in, registering
    // callbacks or sending anything. An unsupported policy is a hard failure.
    EOS_P2P_SetRelayControlOptions policy = { EOS_P2P_SETRELAYCONTROL_API_LATEST };
    policy.RelayControl = EOS_RC_ForceRelays;
    if (!game.p2p || !game.connect || !game.lobby ||
        EOS_P2P_SetRelayControl(game.p2p, &policy) != EOS_Success || !forced()) {
        fail("Forced relay unavailable", EOS_Disabled);
        CoopRelease();
        return 0;
    }
    EOS_P2P_SetPacketQueueSizeOptions limits = { EOS_P2P_SETPACKETQUEUESIZE_API_LATEST };
    limits.IncomingPacketQueueMaxSizeBytes = 4194304;
    limits.OutgoingPacketQueueMaxSizeBytes = 4194304;
    EOS_P2P_SetPacketQueueSize(game.p2p, &limits);
    EOS_Connect_AddNotifyAuthExpirationOptions auth = { EOS_CONNECT_ADDNOTIFYAUTHEXPIRATION_API_LATEST };
    game.expiration = EOS_Connect_AddNotifyAuthExpiration(game.connect, &auth, NULL, refresh);
    if (!game.expiration) { fail("Connect notifications", EOS_UnexpectedError); CoopRelease(); return 0; }
    EOS_Connect_CreateDeviceIdOptions identity = { EOS_CONNECT_CREATEDEVICEID_API_LATEST };
    identity.DeviceModel = "Desktop";
    EOS_Connect_CreateDeviceId(game.connect, &identity, NULL, device);
    return 1;
}

API int CoopTick(EOS_ProductUserId *owner)
{
    *owner = NULL;
    if (!forced()) { fail("Forced relay unavailable", EOS_Disabled); return -1; }
    EOS_Platform_Tick(game.platform);
    if (game.failed) return -1;
    if (!game.joined) return 0;
    members();
    if (game.failed) return -1;
    for (int i = 0; i < 4; ++i) {
        EOS_ProductUserId peer = game.pending[i];
        game.pending[i] = NULL;
        if (!allowed(peer)) continue;
        EOS_P2P_AcceptConnectionOptions accept = { EOS_P2P_ACCEPTCONNECTION_API_LATEST };
        accept.LocalUserId = game.me;
        accept.RemoteUserId = peer;
        accept.SocketId = &game.socket;
        if (EOS_P2P_AcceptConnection(game.p2p, &accept) != EOS_Success) remember(game.closed, peer);
    }
    *owner = game.owner;
    return 1;
}

API int CoopSend(EOS_ProductUserId peer, const uint8_t *bytes, int length)
{
    if (!allowed(peer) || !forced() || length <= 0 || length > EOS_P2P_MAX_PACKET_SIZE) return -1;
    EOS_P2P_SendPacketOptions send = { EOS_P2P_SENDPACKET_API_LATEST };
    send.LocalUserId = game.me;
    send.RemoteUserId = peer;
    send.SocketId = &game.socket;
    send.Channel = 0;
    send.bAllowDelayedDelivery = EOS_TRUE;
    send.Reliability = EOS_PR_ReliableOrdered;
    send.Data = bytes;
    send.DataLengthBytes = (uint32_t)length;
    EOS_EResult result = EOS_P2P_SendPacket(game.p2p, &send);
    return result == EOS_Success ? 1 : result == EOS_LimitExceeded ? 0 : -1;
}

API int CoopReceive(EOS_ProductUserId *peer, uint8_t *bytes, int capacity)
{
    *peer = NULL;
    for (int i = 0; i < 4; ++i) {
        if (!game.closed[i]) continue;
        *peer = game.closed[i];
        game.closed[i] = NULL;
        return -1;
    }
    EOS_P2P_ReceivePacketOptions recv = { EOS_P2P_RECEIVEPACKET_API_LATEST };
    recv.LocalUserId = game.me;
    recv.MaxDataSizeBytes = (uint32_t)capacity;
    EOS_P2P_SocketId socket = { EOS_P2P_SOCKETID_API_LATEST };
    uint8_t channel;
    uint32_t length;
    EOS_EResult result = EOS_P2P_ReceivePacket(game.p2p, &recv, peer, &socket, &channel, bytes, &length);
    if (result == EOS_NotFound) return 0;
    if (result != EOS_Success) { *peer = NULL; fail("Receive packet", result); return -1; }
    if (!allowed(*peer) || channel != 0 || strcmp(socket.SocketName, game.socket.SocketName)) return 0;
    return (int)length;
}

API void CoopClose(EOS_ProductUserId peer)
{
    EOS_P2P_CloseConnectionOptions close = { EOS_P2P_CLOSECONNECTION_API_LATEST };
    close.LocalUserId = game.me;
    close.RemoteUserId = peer;
    close.SocketId = &game.socket;
    EOS_P2P_CloseConnection(game.p2p, &close);
}
