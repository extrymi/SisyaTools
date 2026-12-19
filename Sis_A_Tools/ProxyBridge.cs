using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace SisyaTools
{
    // The launcher executes only its own LAN operations. It never accepts a path,
    // registry key, command or a request to operate on behalf of another account.
    internal static class ProxyBridge
    {
        internal static int Launcher;
        private const int Capacity = 32768;

        [DllImport("kernel32.dll")]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);
        [DllImport("kernel32.dll")]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);

        internal static string Sid()
        {
            using (var identity = WindowsIdentity.GetCurrent()) return identity.User.Value;
        }

        private static string Pipe(int worker) { return "SisyaTools-LAN-" + worker; }

        internal static void WaitForWorker(Process worker)
        {
            try
            {
                var acl = new PipeSecurity();
                acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Deny));
                acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(Sid()), PipeAccessRights.FullControl, AccessControlType.Allow));
                acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.ReadWrite, AccessControlType.Allow));
                using (var stop = new CancellationTokenSource())
                using (var pipe = new NamedPipeServerStream(Pipe(worker.Id), PipeDirection.InOut, 1,
                    PipeTransmissionMode.Message, PipeOptions.Asynchronous, Capacity, Capacity, acl))
                {
                    while (!worker.HasExited)
                    {
                        // The worker can exit without opening LAN. Let the pipe finish its
                        // callback instead of closing an AsyncWaitHandle it still needs.
                        var pending = pipe.WaitForConnectionAsync(stop.Token);
                        while (!pending.Wait(500))
                        {
                            if (!worker.HasExited) continue;
                            stop.Cancel();
                            return;
                        }
                        int pid;
                        if (!worker.HasExited && GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) && pid == worker.Id)
                        {
                            Serve(pipe);
                            // Disconnect discards unread bytes. Wait for a bounded acknowledgement.
                            using (var ack = Receive(pipe))
                                if (!ack.ReadBoolean()) throw new IOException("Нет подтверждения LAN.");
                        }
                        pipe.Disconnect();
                    }
                }
            }
            catch (Exception ex)
            {
                // A missing LAN channel must not terminate the elevated menu or lose its exit status.
                Trace.WriteLine("LAN channel unavailable: " + ex.HResult);
                worker.WaitForExit();
            }
        }

        private static void Complete(Task operation, string timeout)
        {
            if (Task.WaitAny(new[] { operation }, 6000) < 0) throw new TimeoutException(timeout);
            operation.GetAwaiter().GetResult();
        }

        private static BinaryReader Receive(PipeStream pipe)
        {
            byte[] data = new byte[Capacity];
            var pending = pipe.ReadAsync(data, 0, data.Length);
            Complete(pending, "Владелец сеанса не ответил.");
            int count = pending.Result;
            if (count < 1 || !pipe.IsMessageComplete) throw new IOException("Недопустимый ответ канала LAN.");
            return new BinaryReader(new MemoryStream(data, 0, count, false), Encoding.UTF8);
        }

        private static void Send(PipeStream pipe, Action<BinaryWriter> message)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                message(writer);
                writer.Flush();
                if (stream.Length > Capacity) throw new IOException("Слишком большой набор параметров LAN.");
                var bytes = stream.ToArray();
                Complete(pipe.WriteAsync(bytes, 0, bytes.Length), "Нет ответа канала LAN.");
            }
        }

        private static ProxySettings Read(BinaryReader reader)
        {
            return new ProxySettings(reader.ReadInt32(), reader.ReadString(), reader.ReadString(), reader.ReadString());
        }

        private static void Write(BinaryWriter writer, ProxySettings data)
        {
            writer.Write(data.Flags);
            writer.Write(data.Server);
            writer.Write(data.Bypass);
            writer.Write(data.Pac);
        }

        private static void Serve(PipeStream pipe)
        {
            ProxySettings result;
            try
            {
                using (var request = Receive(pipe))
                {
                    if (request.ReadString() != Sid()) throw new InvalidOperationException("Другой владелец процесса запуска.");
                    result = request.ReadBoolean() ? LanOptions.Save(Read(request), Read(request)) : LanOptions.Read();
                }
            }
            catch (TimeoutException) { throw; }
            catch (Exception ex)
            {
                Send(pipe, w => { w.Write(false); w.Write(NetworkCommands.Failure(ex)); });
                return;
            }
            Send(pipe, w => { w.Write(true); Write(w, result); });
        }

        internal static ProxySettings Exchange(string sid, ProxySettings original = null, ProxySettings next = null)
        {
            if (sid == Sid()) return next == null ? LanOptions.Read() : LanOptions.Save(original, next);
            if (Launcher == 0) throw new InvalidOperationException("Нужен запуск из сеанса выбранного пользователя.");
            using (var self = Process.GetCurrentProcess())
            using (var client = new NamedPipeClientStream(".", Pipe(self.Id), PipeDirection.InOut,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous))
            {
                client.Connect(1500);
                int pid;
                if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out pid) || pid != Launcher)
                    throw new IOException("Не подтверждён процесс запуска.");
                client.ReadMode = PipeTransmissionMode.Message;
                Send(client, w => {
                    w.Write(sid);
                    w.Write(next != null);
                    if (next != null) { Write(w, original); Write(w, next); }
                });
                using (var response = Receive(client))
                {
                    Send(client, w => w.Write(true));
                    if (!response.ReadBoolean()) throw new IOException(NetworkAdapter.Clean(response.ReadString()));
                    return Read(response);
                }
            }
        }
    }
}
