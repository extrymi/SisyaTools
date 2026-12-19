using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;

namespace SisyaTools
{
    internal static class ResolverProbe
    {
        internal const string Name = "yandex.ru";
        private const ushort TypeA = 1;
        private const ulong NoCache = 8, NoHosts = 64, NoNetBios = 128, WireOnly = 256,
            NoMulticast = 2048, FullyQualified = 4096;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Request
        {
            public uint Version;
            public string Name;
            public ushort Type;
            public ulong Options;
            public IntPtr Servers;
            public uint Index;
            public IntPtr Callback, Context;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Result
        {
            public uint Version;
            public int Status;
            public ulong Options;
            public IntPtr Records, Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ARecord
        {
            public IntPtr Next, Name;
            public ushort Type, Size;
            public uint Flags, Ttl, Reserved, Address;
        }

        [DllImport("dnsapi.dll", ExactSpelling = true)]
        private static extern int DnsQueryEx(ref Request request, ref Result result, IntPtr cancel);
        [DllImport("dnsapi.dll", ExactSpelling = true)]
        private static extern void DnsFree(IntPtr records, int kind);

        internal static bool LayoutValid()
        {
            return Marshal.SizeOf(typeof(Request)) == (IntPtr.Size == 8 ? 64 : 40) &&
                Marshal.SizeOf(typeof(Result)) == (IntPtr.Size == 8 ? 32 : 24) &&
                Marshal.OffsetOf(typeof(ARecord), "Address").ToInt32() == 2 * IntPtr.Size + 16;
        }

        internal static string Failure(int code)
        {
            switch (code)
            {
                case 9003: return "Имя не найдено";
                case 9005: return "Получен отказ";
                case 9501: return "Нет записей";
                case 1460:
                case 10060: return "Истекло время ожидания";
                default: return "Ошибка DNS";
            }
        }

        internal static ProbeResult Query(IPAddress server, uint route)
        {
            if (!LayoutValid()) return new ProbeResult(ProbeStatus.Skipped, "Неверная структура DNS.");
            // DNS_ADDR_ARRAY followed by a single DNS_ADDR with zeroed reserved fields.
            const int header = 32, addressLength = 64, freeRecordList = 1;
            var bytes = new byte[header + addressLength];
            bytes[0] = bytes[4] = 1;
            bytes[12] = (byte)server.AddressFamily;
            var address = new IPEndPoint(server, 53).Serialize();
            for (int i = 0; i < address.Size; ++i) bytes[header + i] = address[i];
            var request = new Request { Version = 1, Name = Name + ".", Type = TypeA,
                Options = NoCache | NoHosts | NoNetBios | WireOnly | NoMulticast | FullyQualified };
            var result = new Result { Version = 1 };
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                request.Servers = handle.AddrOfPinnedObject();
                int code = DnsQueryEx(ref request, ref result, IntPtr.Zero);
                if (code == 0) code = result.Status;
                if (code != 0) return new ProbeResult(ProbeStatus.Error, Failure(code) + " (код " + code + ")", 0, route);
                var addresses = new List<string>();
                for (IntPtr ptr = result.Records; ptr != IntPtr.Zero; )
                {
                    var record = (ARecord)Marshal.PtrToStructure(ptr, typeof(ARecord));
                    if (record.Type == TypeA && record.Size == 4)
                        addresses.Add(new IPAddress(BitConverter.GetBytes(record.Address)).ToString());
                    ptr = record.Next;
                }
                return addresses.Count == 0 ? new ProbeResult(ProbeStatus.Warning, "Нет записей A.", 0, route) :
                    new ProbeResult(ProbeStatus.Ok, String.Join(", ", addresses), 0, route);
            }
            finally
            {
                handle.Free();
                if (result.Records != IntPtr.Zero) DnsFree(result.Records, freeRecordList);
            }
        }
    }
}
