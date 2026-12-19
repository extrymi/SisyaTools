using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

namespace SisyaTools
{
    internal interface IProbeWorker : IDisposable
    {
        bool Done { get; }
        ProbeResult Result();
    }

    // Framework DNS and PAC calls may outlive Abort(). Each blocking probe runs in
    // a private copy of this EXE. Only this invocation's workers can return results.
    internal sealed class ProbeWorker : IProbeWorker
    {
        private readonly Process process;
        internal const string Argument = "--network-read";

        internal ProbeWorker(Probe probe)
        {
            if (Encoding.UTF8.GetByteCount(probe.Target) > 3072) throw new ArgumentException("Слишком длинная цель.");
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, Argument) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            process = Process.Start(start);
            if (process == null) throw new IOException("Windows не запустила проверку.");
            try
            {
                using (var input = new BinaryWriter(process.StandardInput.BaseStream, Encoding.UTF8))
                {
                    input.Write((byte)probe.Kind);
                    input.Write(probe.Target);
                }
            }
            catch { Dispose(); throw; }
        }

        public bool Done { get { return process.HasExited; } }

        public ProbeResult Result()
        {
            if (process.ExitCode != 0) throw new IOException("Ошибка проверки " + process.ExitCode);
            using (var output = new BinaryReader(process.StandardOutput.BaseStream, Encoding.UTF8))
                return new ProbeResult((ProbeStatus)output.ReadInt32(), output.ReadString(), output.ReadInt32(), output.ReadUInt32());
        }

        public void Dispose()
        {
            using (process)
            {
                if (process.HasExited) return;
                try { process.Kill(); }
                catch (InvalidOperationException) { if (!process.HasExited) throw; }
                if (!process.WaitForExit(1000)) throw new TimeoutException("Не подтверждена остановка проверки.");
            }
        }

        // Framework creates a StreamWriter before we can use its BaseStream.
        // Depending on the console encoding that writer has already sent a BOM.
        internal static ProbeKind ReadKind(BinaryReader input)
        {
            int first = input.ReadByte();
            if (first == 0xef && input.ReadByte() == 0xbb && input.ReadByte() == 0xbf ||
                first == 0xff && input.ReadByte() == 0xfe || first == 0xfe && input.ReadByte() == 0xff)
                first = input.ReadByte();
            if (!Enum.IsDefined(typeof(ProbeKind), first)) throw new InvalidDataException("Недопустимый вид проверки.");
            return (ProbeKind)first;
        }

        internal static int Child()
        {
            try
            {
                if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
                using (var input = new BinaryReader(Console.OpenStandardInput(), Encoding.UTF8))
                using (var output = new BinaryWriter(Console.OpenStandardOutput(), Encoding.UTF8))
                {
                    var kind = ReadKind(input);
                    var result = NetworkProbes.Execute(kind, input.ReadString());
                    output.Write((int)result.Status);
                    // Bound the response below the pipe capacity even for UTF-8.
                    output.Write(result.Info.Substring(0, Math.Min(900, result.Info.Length)));
                    output.Write(result.Code);
                    output.Write(result.Interface);
                }
                return 0;
            }
            catch (Exception ex) { return ex.HResult == 0 ? 1 : ex.HResult; }
        }
    }

    internal sealed class ProbeRunner
    {
        private sealed class Running
        {
            internal Probe Probe;
            internal IProbeWorker Worker;
            internal long Started;
        }

        internal Func<Probe, IProbeWorker> Start = p => new ProbeWorker(p);
        internal Func<long> Millis;
        internal Action Wait = () => Thread.Sleep(40);

        internal ProbeRunner()
        {
            var watch = Stopwatch.StartNew();
            Millis = () => watch.ElapsedMilliseconds;
        }

        internal void Run(List<Probe> jobs, int budget, Func<string, bool> cancelled)
        {
            foreach (var job in jobs) { job.Answer = null; job.Elapsed = 0; }
            long start = Millis();
            int next = 0;
            var running = new List<Running>();
            string stop = "Истёк общий срок.";
            try
            {
                while (next < jobs.Count || running.Count != 0)
                {
                    if (Millis() - start >= budget) break;
                    string label = running.Count == 0 ? jobs[next].Label : running[0].Probe.Label;
                    if (cancelled((next - running.Count) + "/" + jobs.Count + "  " + label)) { stop = "Отменено."; break; }
                    while (next < jobs.Count && running.Count < 3)
                    {
                        var job = jobs[next++];
                        try { running.Add(new Running { Probe = job, Started = Millis(), Worker = Start(job) }); }
                        catch (Exception ex) { job.Answer = new ProbeResult(ProbeStatus.Skipped, NetworkCommands.Failure(ex)); }
                    }
                    foreach (var active in running.ToArray())
                    {
                        var job = active.Probe;
                        job.Elapsed = Millis() - active.Started;
                        try
                        {
                            if (active.Worker.Done) job.Answer = active.Worker.Result();
                            else if (job.Elapsed >= (job.Kind == ProbeKind.TimedWeb ? 9000 : 5500))
                                job.Answer = new ProbeResult(ProbeStatus.Warning, "Истекло время пробы.");
                            else continue;
                        }
                        catch (Exception ex) { job.Answer = new ProbeResult(ProbeStatus.Skipped, NetworkCommands.Failure(ex)); }
                        running.Remove(active);
                        Close(active);
                    }
                    if (running.Count > 0) Wait();
                }
            }
            finally
            {
                foreach (var job in jobs.Where(p => p.Answer == null)) job.Answer = new ProbeResult(ProbeStatus.Skipped, stop);
                foreach (var item in running) Close(item);
            }
        }

        private static void Close(Running active)
        {
            try { active.Worker.Dispose(); }
            catch (Exception ex) { active.Probe.Answer = new ProbeResult(ProbeStatus.Error, NetworkCommands.Failure(ex)); }
        }
    }
}
