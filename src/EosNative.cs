using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CoopPlay
{
    internal static class JoinCode
    {
        public const string Switch = "+coopplay";
        public static string Generate() => BitConverter.ToString(Protocol.Nonce(), 0, 10).Replace("-", "");

        public static string Parse(string value)
        {
            value = (value ?? "").Trim().ToUpperInvariant();
            if (value.Length != 20) return null;
            foreach (char c in value)
                if (!(c >= '0' && c <= '9' || c >= 'A' && c <= 'F')) return null;
            return value;
        }

        public static string Invitation(string[] args)
        {
            for (int i = 0; i + 1 < args.Length; i++)
                if (args[i] == Switch) return Parse(args[i + 1]);
            return null;
        }
    }

    internal static class EosConfig
    {
        public static readonly string[] Keys = { "ProductId", "SandboxId", "DeploymentId", "ClientId", "ClientSecret" };

        public static string[] Load(string code, Func<string, string> setting)
        {
            if (JoinCode.Parse(code) == null) throw new ArgumentException("Enter the 20-character lobby code.");
            return Array.ConvertAll(Keys, key => {
                var value = setting(key);
                if (string.IsNullOrEmpty(value)) throw new IOException("Private online play requires EOS " + key + " in the CoopPlay configuration.");
                return value;
            });
        }
    }

    // Bind only the small C ABI in native/. EOS structs and callbacks stay
    // inside the matching SDK build, outside Unity's .NET 3.5 marshaler.
    internal sealed class EosNative : IRelay
    {
        const string Library = "CoopPlayEOS";
        const CallingConvention C = CallingConvention.Cdecl;
        [DllImport(Library, CallingConvention = C)] static extern int CoopOpen(int host, string code,
            string product, string sandbox, string deployment, string client, string secret);
        [DllImport(Library, CallingConvention = C)] static extern int CoopTick(out IntPtr owner);
        [DllImport(Library, CallingConvention = C)] static extern int CoopSend(IntPtr peer, byte[] data, int length);
        [DllImport(Library, CallingConvention = C)] static extern int CoopReceive(out IntPtr peer, [Out] byte[] data, int capacity);
        [DllImport(Library, CallingConvention = C)] static extern void CoopClose(IntPtr peer);
        [DllImport(Library, CallingConvention = C)] static extern void CoopRelease();
        [DllImport(Library, CallingConvention = C)] static extern IntPtr CoopError();
        bool open;

        public EosNative(bool host, string code, Func<string, string> setting)
        {
            var config = EosConfig.Load(code, setting);
            try
            {
                if (CoopOpen(host ? 1 : 0, code, config[0], config[1], config[2], config[3], config[4]) != 1)
                    throw Error();
                open = true;
            }
            catch (Exception e) when (e is DllNotFoundException || e is BadImageFormatException || e is EntryPointNotFoundException)
            {
                throw new IOException("Install matching CoopPlayEOS and EOS SDK libraries for private play.", e);
            }
        }

        static IOException Error() => new IOException("EOS: " + Marshal.PtrToStringAnsi(CoopError()));
        public IntPtr Owner { get; private set; }

        public bool Tick()
        {
            int result = CoopTick(out var owner);
            if (result < 0) throw Error();
            Owner = owner;
            return result == 1;
        }

        public bool Send(IntPtr peer, byte[] packet, int length)
        {
            int result = CoopSend(peer, packet, length);
            if (result < 0) throw new IOException("EOS relay send failed.");
            return result == 1;
        }

        public int Receive(out IntPtr peer, byte[] packet)
        {
            int size = CoopReceive(out peer, packet, packet.Length);
            if (size < 0 && peer == IntPtr.Zero) throw Error();
            return size;
        }

        public void Close(IntPtr peer) => CoopClose(peer);
        public void Dispose()
        {
            if (open) CoopRelease();
            open = false;
        }
    }
}
