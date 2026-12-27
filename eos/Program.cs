using System;
using System.IO;
using System.Collections.Generic;

namespace CoopPlay
{
    internal static class Program
    {
        static int Main()
        {
            var reader = new BinaryReader(new BufferedStream(Console.OpenStandardInput()));
            var writer = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput()));
            try
            {
                if (reader.ReadInt32() != EosPipe.Version) throw new IOException("Incompatible EOS helper.");
                bool check = reader.ReadBoolean();
                using var session = new EosSession();
                session.Open(reader, check);
                var incoming = new List<EosPipe>();
                while (true)
                {
                    int count = reader.ReadInt32();
                    if (count == -1) return 0;
                    if (count < 0 || count > EosPipe.Batch) throw new IOException("Invalid EOS batch.");
                    incoming.Clear();
                    int accepted = 0;
                    for (int i = 0; i < count; i++)
                    {
                        var message = EosPipe.Read(reader);
                        // On a full SDK queue leave the unsent suffix with the caller.
                        if (check)
                        {
                            // Exercise retries during offline preflight, too.
                            if (accepted >= EosPipe.Batch / 2) continue;
                            incoming.Add(message);
                            accepted++;
                        }
                        else if (accepted == i && session.Send(message)) accepted++;
                    }
                    // Offline preflight echoes frames without logging in or becoming ready.
                    int owner = check ? 0 : session.Poll(incoming);
                    writer.Write(accepted);
                    writer.Write(owner);
                    session.WriteMembers(writer);
                    writer.Write(incoming.Count);
                    foreach (var message in incoming) message.Write(writer);
                    writer.Flush();
                }
            }
            catch (EndOfStreamException) { return 0; }
            catch (Exception error)
            {
                try
                {
                    writer.Write(-1);
                    writer.Write(error is IOException ? error.Message : "EOS SDK failure (" + error.GetType().Name + ").");
                    writer.Flush();
                }
                catch (IOException) { }
                return 1;
            }
        }
    }
}
