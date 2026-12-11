// NetMon.cs — 提权子进程：ETW 采集每个进程的网络字节，经命名管道发给主进程
// 只在这个 exe 以 "--netmon <pipe> <parentPid>" 启动时运行；不参与单实例互斥。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Radar
{
    internal static class NetMon
    {
        const string SESSION = "RadarNGNetMon7A3F";
        static readonly Guid PROV = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");
        const ulong KEYWORDS = 0x8000000000000030UL;   // IPv4(0x10) | IPv6(0x20)
        const int LEVEL = 4;                            // Informational
        const int WNODE_FLAG_TRACED_GUID = 0x00020000;
        const int EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
        const int PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
        const int PROCESS_TRACE_MODE_EVENT_RECORD = unchecked((int)0x10000000);
        const int ERROR_ALREADY_EXISTS = 1830;

        [DllImport("advapi32.dll", EntryPoint = "StartTraceW", CharSet = CharSet.Unicode)]
        static extern int StartTrace(out ulong session, string name, IntPtr props);
        [DllImport("advapi32.dll", EntryPoint = "EnableTraceEx2")]
        static extern int EnableTraceEx2(ulong session, ref Guid provider, int control,
            byte level, ulong matchAny, ulong matchAll, uint timeout, IntPtr extra);
        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", CharSet = CharSet.Unicode)]
        static extern ulong OpenTrace(IntPtr logFile);
        [DllImport("advapi32.dll")]
        static extern int ProcessTrace(ref ulong handle, int count, IntPtr start, IntPtr end);
        [DllImport("advapi32.dll")]
        static extern int CloseTrace(ulong handle);
        [DllImport("advapi32.dll", EntryPoint = "ControlTraceW", CharSet = CharSet.Unicode)]
        static extern int ControlTrace(ulong session, string name, IntPtr props, int control);

        delegate void RecordCallback(IntPtr record);
        static readonly RecordCallback _cb = OnRecord;   // 必须保持引用，否则回调被 GC 回收

        static readonly object _lock = new object();
        static readonly Dictionary<uint, long[]> _total = new Dictionary<uint, long[]>();
        static volatile bool _stop;
        static NamedPipeServerStream _pipe;

        static void Log(string s)
        {
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\RadarNG";
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(dir + @"\netmon.log",
                    DateTime.Now.ToString("HH:mm:ss.fff ") + s + "\n", Encoding.UTF8);
            }
            catch { }
        }

        // EVENT_RECORD x64 偏移：ProcessId@12、EventDescriptor.Id@40、UserDataLength@86、UserData@96
        static void OnRecord(IntPtr rec)
        {
            try
            {
                int id = (int)(ushort)Marshal.ReadInt16(rec, 40);
                int len = (int)(ushort)Marshal.ReadInt16(rec, 86);
                if (len < 8) return;
                IntPtr ud = Marshal.ReadIntPtr(rec, 96);
                if (ud == IntPtr.Zero) return;

                uint pid = (uint)Marshal.ReadInt32(ud, 0);
                uint bytes = (uint)Marshal.ReadInt32(ud, 4);
                if (pid == 0 || bytes == 0) return;

                bool up = id == 10 || id == 26 || id == 42 || id == 58;
                bool down = id == 11 || id == 27 || id == 43 || id == 59;
                if (!up && !down) return;

                lock (_lock)
                {
                    long[] v;
                    if (!_total.TryGetValue(pid, out v)) { v = new long[2]; _total[pid] = v; }
                    v[up ? 0 : 1] += bytes;
                }
            }
            catch { }
        }

        static void Zero(IntPtr p, int n)
        {
            for (int i = 0; i < n; i++) Marshal.WriteByte(p, i, 0);
        }

        static IntPtr MakeProps()
        {
            // EVENT_TRACE_PROPERTIES = 120 字节（x64），后面追加 128 字节放 session 名
            IntPtr props = Marshal.AllocHGlobal(248);
            Zero(props, 248);
            Marshal.WriteInt32(props, 0, 248);                       // Wnode.BufferSize
            Marshal.WriteInt32(props, 44, WNODE_FLAG_TRACED_GUID);   // Wnode.Flags
            Marshal.WriteInt32(props, 48, 64);                       // 每个缓冲区 64KB
            Marshal.WriteInt32(props, 64, EVENT_TRACE_REAL_TIME_MODE);
            Marshal.WriteInt32(props, 116, 120);                     // LoggerNameOffset
            byte[] name = Encoding.Unicode.GetBytes(SESSION + "\0");
            Marshal.Copy(name, 0, (IntPtr)(props.ToInt64() + 120), name.Length);
            return props;
        }

        static void PipeThread(string pipeName, int parentPid)
        {
            try
            {
                _pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.None);
                Log("pipe created, waiting client");
                _pipe.WaitForConnection();
                Log("client connected");

                // 主程序写 'X' 表示主动停止；另监控父进程退出作为兜底
                var rd = new Thread(delegate ()
                {
                    try
                    {
                        while (_pipe.IsConnected)
                        {
                            int b = _pipe.ReadByte();
                            if (b < 0 || b == (int)'X') { _stop = true; break; }
                        }
                    }
                    catch { }
                });
                rd.IsBackground = true;
                rd.Start();

                var last = new Dictionary<uint, long[]>();
                while (!_stop && _pipe.IsConnected)
                {
                    Thread.Sleep(500);
                    try
                    {
                        var pp = Process.GetProcessById(parentPid);
                        if (pp.HasExited) { _stop = true; break; }
                    }
                    catch { _stop = true; break; }

                    var sb = new StringBuilder();
                    lock (_lock)
                    {
                        foreach (var kv in _total)
                        {
                            long[] now = kv.Value;
                            long[] prev;
                            if (!last.TryGetValue(kv.Key, out prev)) prev = new long[2];
                            long du = now[0] - prev[0], dd = now[1] - prev[1];
                            sb.Append(kv.Key).Append('|')
                              .Append(du).Append('|').Append(dd).Append('|')
                              .Append(now[0]).Append('|').Append(now[1]).Append('\n');
                        }
                        last.Clear();
                        foreach (var kv in _total) last[kv.Key] = new long[] { kv.Value[0], kv.Value[1] };
                    }
                    if (sb.Length == 0) sb.Append("KEEPALIVE\n");
                    byte[] buf = Encoding.UTF8.GetBytes(sb.ToString());
                    try { _pipe.Write(buf, 0, buf.Length); _pipe.Flush(); }
                    catch { break; }
                }
                Log("pipe loop ended");
            }
            catch (Exception ex) { Log("pipe err " + ex.Message); }
            finally { try { if (_pipe != null) _pipe.Dispose(); } catch { } }
        }

        /// <summary>仅由 Program.Main 在 --netmon 参数下调用。</summary>
        public static void Run(string pipeName, int parentPid)
        {
            Log("=== netmon start ===");

            var pt = new Thread(delegate () { PipeThread(pipeName, parentPid); });
            pt.IsBackground = true;
            pt.Start();
            Thread.Sleep(150);

            IntPtr props = MakeProps();
            ulong session;
            int r = StartTrace(out session, SESSION, props);
            if (r == ERROR_ALREADY_EXISTS)
            {
                Log("stale session, stopping");
                ControlTrace(0, SESSION, props, 1);      // EVENT_TRACE_CONTROL_STOP
                Thread.Sleep(200);
                r = StartTrace(out session, SESSION, props);
            }
            if (r != 0)
            {
                Log("StartTrace failed " + r);
                SendError("无法启动系统追踪（错误 " + r + "）");
                Thread.Sleep(1000);
                return;
            }
            Log("session started " + session);

            Guid g = PROV;
            r = EnableTraceEx2(session, ref g, 1, LEVEL, KEYWORDS, 0, 0, IntPtr.Zero);
            if (r != 0)
            {
                Log("EnableTraceEx2 failed " + r);
                SendError("无法启用网络事件（错误 " + r + "）");
            }
            else Log("provider enabled");

            // EVENT_TRACE_LOGFILEW x64 布局：LoggerName@8、ProcessTraceMode@28、EventRecordCallback@496
            IntPtr lf = Marshal.AllocHGlobal(520);
            Zero(lf, 520);
            byte[] sname = Encoding.Unicode.GetBytes(SESSION + "\0");
            Marshal.Copy(sname, 0, (IntPtr)(lf.ToInt64() + 8), sname.Length); // 临时占位，下面换成堆指针
            IntPtr namePtr = Marshal.StringToHGlobalUni(SESSION);
            Marshal.WriteIntPtr(lf, 8, namePtr);
            Marshal.WriteInt32(lf, 28, PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD);
            Marshal.WriteIntPtr(lf, 496, Marshal.GetFunctionPointerForDelegate(_cb));

            ulong th = OpenTrace(lf);
            if (th == ulong.MaxValue)
            {
                Log("OpenTrace failed");
                SendError("无法连接追踪会话");
            }
            else
            {
                Log("trace opened, processing");
                int pr = ProcessTrace(ref th, 1, IntPtr.Zero, IntPtr.Zero);
                Log("ProcessTrace returned " + pr);
                CloseTrace(th);
            }

            ControlTrace(session, SESSION, props, 1);
            Marshal.FreeHGlobal(namePtr);
            Marshal.FreeHGlobal(lf);
            Marshal.FreeHGlobal(props);
            Log("=== netmon stop ===");
        }

        static void SendError(string msg)
        {
            try
            {
                if (_pipe == null) return;
                byte[] b = Encoding.UTF8.GetBytes("ERR|" + msg + "\n");
                _pipe.Write(b, 0, b.Length);
                _pipe.Flush();
            }
            catch { }
        }
    }
}
