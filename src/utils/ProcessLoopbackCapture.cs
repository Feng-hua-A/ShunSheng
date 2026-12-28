using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LiveCaptionsTranslator.utils
{
    public record AudioAppOption(string ProcessName, int ProcessId, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    /// <summary>
    /// Windows 10 (20348+) / Windows 11 原生单进程树音频环回捕获（Process Loopback）。
    /// 只抓指定应用（如 Edge / PotPlayer / Chrome）的声音，彻底隔离微信/系统杂音。
    /// </summary>
    public sealed class ProcessLoopbackCapture : IDisposable
    {
        private const string VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK = "VAD\\Process_Loopback";
        private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        private const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
        private const int AUDCLNT_SHAREMODE_SHARED = 0;
        private const int AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK = 1;
        private const int PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE = 0;
        private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

        private static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

        private readonly uint targetPid;
        private IAudioClient? audioClient;
        private IAudioCaptureClient? captureClient;
        private CancellationTokenSource? cts;
        private Task? captureTask;
        private IntPtr eventHandle = IntPtr.Zero;
        private volatile bool isRecording;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(16000, 1);

        public event Action<float[]>? SamplesAvailable;
        public event Action<Exception?>? RecordingStopped;

        public ProcessLoopbackCapture(int processId)
        {
            targetPid = (uint)processId;
        }

        public static List<AudioAppOption> EnumerateAudioApps()
        {
            var list = new List<AudioAppOption>
            {
                new("", 0, I18n.T("全部系统声音（默认）", "All System Audio (Default)"))
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = dev.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    try
                    {
                        var sess = sessions[i];
                        int pid = (int)sess.GetProcessID;
                        if (pid <= 0) continue;
                        using var proc = Process.GetProcessById(pid);
                        string pname = proc.ProcessName;
                        if (string.IsNullOrWhiteSpace(pname) ||
                            pname.Equals("LiveCaptionsTranslator-ZH-CN", StringComparison.OrdinalIgnoreCase) ||
                            pname.Equals("LiveCaptions", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (!seen.Add(pname)) continue;
                        string title = string.IsNullOrWhiteSpace(proc.MainWindowTitle)
                            ? pname
                            : $"{pname} — {(proc.MainWindowTitle.Length > 20 ? proc.MainWindowTitle[..20] + "..." : proc.MainWindowTitle)}";
                        list.Add(new AudioAppOption(pname, pid, title));
                    }
                    catch { }
                }
            }
            catch { }

            // 补充常见浏览器/播放器（即使当前暂未出声也方便提前选择）
            foreach (var common in new[] { "msedge", "chrome", "PotPlayerMini64", "PotPlayerMini", "vlc", "mpv", "firefox" })
            {
                if (seen.Contains(common)) continue;
                var procs = Process.GetProcessesByName(common);
                if (procs.Length > 0)
                {
                    int pid = procs[0].Id;
                    foreach (var p in procs) p.Dispose();
                    seen.Add(common);
                    list.Add(new AudioAppOption(common, pid, $"{common}（已运行）"));
                }
            }

            return list;
        }

        public static int ResolveTargetPid(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return 0;
            try
            {
                // 优先取当前在音频会话里活跃的那个 PID（对多进程浏览器最准）
                using var enumerator = new MMDeviceEnumerator();
                using var dev = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                var sessions = dev.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    try
                    {
                        int pid = (int)sessions[i].GetProcessID;
                        if (pid <= 0) continue;
                        using var p = Process.GetProcessById(pid);
                        if (p.ProcessName.Equals(processName, StringComparison.OrdinalIgnoreCase))
                            return pid;
                    }
                    catch { }
                }
            }
            catch { }

            var procs = Process.GetProcessesByName(processName);
            if (procs.Length == 0) return 0;
            // 选择最老的主进程（通常是浏览器父进程，INCLUDE_TARGET_PROCESS_TREE 会覆盖全部子进程）
            Process? best = procs.OrderBy(p =>
            {
                try { return p.StartTime; } catch { return DateTime.MaxValue; }
            }).FirstOrDefault();
            int result = best?.Id ?? procs[0].Id;
            foreach (var p in procs) p.Dispose();
            return result;
        }

        public void StartRecording()
        {
            if (isRecording) return;

            var activateParams = new AUDIOCLIENT_ACTIVATION_PARAMS
            {
                ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
                ProcessLoopbackParams = new AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
                {
                    TargetProcessId = targetPid,
                    ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE
                }
            };

            int paramSize = Marshal.SizeOf<AUDIOCLIENT_ACTIVATION_PARAMS>();
            IntPtr paramPtr = Marshal.AllocCoTaskMem(paramSize);
            try
            {
                Marshal.StructureToPtr(activateParams, paramPtr, false);
                var propVar = new PROPVARIANT_BLOB
                {
                    vt = 65, // VT_BLOB
                    cbSize = (uint)paramSize,
                    pBlobData = paramPtr
                };

                var handler = new ActivationHandler();
                int hr = ActivateAudioInterfaceAsync(
                    VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK,
                    IID_IAudioClient,
                    ref propVar,
                    handler,
                    out _);
                Marshal.ThrowExceptionForHR(hr);

                audioClient = handler.WaitForClient(3000);
            }
            finally
            {
                Marshal.FreeCoTaskMem(paramPtr);
            }

            // 请求 16kHz 单声道 Float32（Process Loopback 原生支持自动混音重采样，极大降低开销！）
            var wfex = new WAVEFORMATEX
            {
                wFormatTag = 3, // WAVE_FORMAT_IEEE_FLOAT
                nChannels = 1,
                nSamplesPerSec = 16000,
                wBitsPerSample = 32,
                nBlockAlign = 4,
                nAvgBytesPerSec = 64000,
                cbSize = 0
            };

            IntPtr fmtPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WAVEFORMATEX>());
            try
            {
                Marshal.StructureToPtr(wfex, fmtPtr, false);
                int hrInit = audioClient.Initialize(
                    AUDCLNT_SHAREMODE_SHARED,
                    AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK,
                    10_000_000 / 2, // 500ms buffer
                    0,
                    fmtPtr,
                    IntPtr.Zero);
                Marshal.ThrowExceptionForHR(hrInit);
            }
            finally
            {
                Marshal.FreeCoTaskMem(fmtPtr);
            }

            eventHandle = CreateEvent(IntPtr.Zero, false, false, null);
            Marshal.ThrowExceptionForHR(audioClient.SetEventHandle(eventHandle));

            Guid capGuid = IID_IAudioCaptureClient;
            Marshal.ThrowExceptionForHR(audioClient.GetService(ref capGuid, out object capObj));
            captureClient = (IAudioCaptureClient)capObj;

            Marshal.ThrowExceptionForHR(audioClient.Start());
            isRecording = true;
            cts = new CancellationTokenSource();
            captureTask = Task.Run(() => ReadLoop(cts.Token));
        }

        private void ReadLoop(CancellationToken token)
        {
            Exception? stopEx = null;
            try
            {
                while (!token.IsCancellationRequested && isRecording)
                {
                    WaitForSingleObject(eventHandle, 100);
                    if (token.IsCancellationRequested || captureClient == null) break;

                    while (true)
                    {
                        int hrNext = captureClient.GetNextPacketSize(out uint packetFrames);
                        if (hrNext != 0 || packetFrames == 0) break;

                        int hrGet = captureClient.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                        if (hrGet != 0) break;

                        try
                        {
                            if (numFrames > 0)
                            {
                                float[] samples = new float[numFrames];
                                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) == 0 && dataPtr != IntPtr.Zero)
                                {
                                    Marshal.Copy(dataPtr, samples, 0, (int)numFrames);
                                }
                                SamplesAvailable?.Invoke(samples);
                            }
                        }
                        finally
                        {
                            captureClient.ReleaseBuffer(numFrames);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                stopEx = ex;
            }
            finally
            {
                RecordingStopped?.Invoke(stopEx);
            }
        }

        public void StopRecording()
        {
            isRecording = false;
            try { cts?.Cancel(); } catch { }
            try { captureTask?.Wait(400); } catch { }
            try { audioClient?.Stop(); } catch { }
        }

        public void Dispose()
        {
            StopRecording();
            cts?.Dispose();
            if (eventHandle != IntPtr.Zero)
            {
                CloseHandle(eventHandle);
                eventHandle = IntPtr.Zero;
            }
            if (captureClient != null)
            {
                Marshal.ReleaseComObject(captureClient);
                captureClient = null;
            }
            if (audioClient != null)
            {
                Marshal.ReleaseComObject(audioClient);
                audioClient = null;
            }
        }

        #region Win32 & COM Interop

        [DllImport("mmdevapi.dll", ExactSpelling = true, PreserveSig = true)]
        private static extern int ActivateAudioInterfaceAsync(
            [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
            ref PROPVARIANT_BLOB activationParams,
            IActivateAudioInterfaceCompletionHandler completionHandler,
            out IntPtr activationOperation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS
        {
            public uint TargetProcessId;
            public int ProcessLoopbackMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AUDIOCLIENT_ACTIVATION_PARAMS
        {
            public int ActivationType;
            public AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS ProcessLoopbackParams;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT_BLOB
        {
            public ushort vt;
            public ushort wReserved1;
            public ushort wReserved2;
            public ushort wReserved3;
            public uint cbSize;
            public IntPtr pBlobData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceCompletionHandler
        {
            void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
        }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IActivateAudioInterfaceAsyncOperation
        {
            void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
            int GetBufferSize(out uint pNumBufferFrames);
            int GetStreamLatency(out long phnsLatency);
            int GetCurrentPadding(out uint pNumPaddingFrames);
            int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            int GetMixFormat(out IntPtr ppDeviceFormat);
            int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            int Start();
            int Stop();
            int Reset();
            int SetEventHandle(IntPtr eventHandle);
            int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
            int ReleaseBuffer(uint NumFramesRead);
            int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        private sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler
        {
            private readonly ManualResetEventSlim done = new(false);
            private IAudioClient? client;
            private int hrResult;

            public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation)
            {
                try
                {
                    activateOperation.GetActivateResult(out hrResult, out object obj);
                    if (hrResult == 0)
                        client = (IAudioClient)obj;
                }
                catch (Exception ex)
                {
                    hrResult = ex.HResult;
                }
                finally
                {
                    done.Set();
                }
            }

            public IAudioClient WaitForClient(int timeoutMs)
            {
                if (!done.Wait(timeoutMs))
                    throw new TimeoutException("激活进程独立音频捕获超时");
                if (hrResult != 0)
                    Marshal.ThrowExceptionForHR(hrResult);
                return client ?? throw new InvalidOperationException("未获取到 IAudioClient 实例");
            }
        }

        #endregion
    }
}
