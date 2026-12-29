using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SherpaOnnx;

namespace LiveCaptionsTranslator.utils
{
    public enum GpuVendor
    {
        Unknown = 0,
        Nvidia = 0x10DE,
        Amd = 0x1002,
        Intel = 0x8086
    }

    public sealed record GpuDeviceInfo(
        int DxgiIndex,
        int CudaIndex,
        string Name,
        GpuVendor Vendor,
        bool IsDiscrete,
        double DedicatedVramGb)
    {
        public string VendorLabel => Vendor switch
        {
            GpuVendor.Nvidia => "NVIDIA",
            GpuVendor.Amd => "AMD",
            GpuVendor.Intel => "Intel",
            _ => "GPU"
        };

        public string KindTag => IsDiscrete ? I18n.T("独显", "dGPU") : I18n.T("核显", "iGPU");

        public string DisplayText => DedicatedVramGb >= 0.5
            ? $"{Name} · {DedicatedVramGb:0.0} GB [{KindTag}]"
            : $"{Name} [{KindTag}]";

        public override string ToString() => DisplayText;
    }

    /// <summary>
    /// 全品牌显卡探测与双后端（NVIDIA CUDA + AMD/Intel/NVIDIA Vulkan）硬件加速调度中心：
    /// 1. 直接调用 Win32 DXGI 1.1 读取精确 64-bit 独立显存与厂商 ID，自动剔除虚拟显示器与软件渲染器；
    /// 2. 核显+独显共存时自动识别并优先推荐独立显卡，避免误把推理丢给核显；
    /// 3. 按需一键下载 CUDA 13.x/12.x 或全品牌 Vulkan 运行时到程序同级 runtimes/ 目录，主包零膨胀。
    /// </summary>
    public static class GpuAccelerator
    {
        private static readonly HttpClient DownloadClient = new() { Timeout = TimeSpan.FromMinutes(20) };
        private static readonly object InitLock = new();

        private static List<GpuDeviceInfo>? cachedGpus;
        private static int cachedNvidiaCudaMajor = 0; // 例如 13 或 12
        private static bool resolverRegistered = false;
        private static bool cudaDllLoadedIntoProcess = false;

        private const string Cuda13Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/v2.0.4/sherpa-onnx-v2.0.4-cuda-13.x-cudnn-9.x-onnxruntime1.28.2-win-x64-cuda.tar.bz2";
        private const string Cuda12Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/v2.0.4/sherpa-onnx-v2.0.4-cuda-12.x-cudnn-9.x-onnxruntime1.28.2-win-x64-cuda.tar.bz2";
        private const string VulkanNupkgUrl = "https://api.nuget.org/v3-flatcontainer/whisper.net.runtime.vulkan/1.9.6/whisper.net.runtime.vulkan.1.9.6.nupkg";

        // 免装系统 CUDA Toolkit 的绿色 NVIDIA 运行时 Wheel（仅提取 DLL 到 runtimes\cuda\）
        private static readonly string[] Cuda13WheelUrls =
        [
            "https://pypi.tuna.tsinghua.edu.cn/packages/37/8c/a1a67a5279c74ee8c81645b7525f20fe9a7470015d5af6c6a0146a9b6977/nvidia_cuda_runtime-13.5.76-py3-none-win_amd64.whl",
            "https://pypi.tuna.tsinghua.edu.cn/packages/a9/c8/1cffcc871945b15f841dc38b0667cc9c47581e355765f6a334e5718bdf5f/nvidia_cublas-13.11.0.59-py3-none-win_amd64.whl",
            "https://pypi.tuna.tsinghua.edu.cn/packages/72/1f/be49a32a69014d8fb1d11542928deb9bb23c187c8164a3b4d091d33986a4/nvidia_cudnn_cu13-9.29.0.40-py3-none-win_amd64.whl"
        ];

        #region Win32 DXGI 1.1 & NativeLibrary 互操作

        private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public long AdapterLuid;
            public uint Flags;
        }

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            [PreserveSig] int EnumAdapters(uint adapter, out IntPtr ppAdapter);
            void MakeWindowAssociation();
            void GetWindowAssociation();
            void CreateSwapChain();
            void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint adapter, out IDXGIAdapter1? ppAdapter);
            [PreserveSig] int IsCurrent();
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData();
            void SetPrivateDataInterface();
            void GetPrivateData();
            void GetParent();
            void EnumOutputs();
            void GetDesc();
            void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
        }

        [DllImport("dxgi.dll", ExactSpelling = true)]
        private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? ppFactory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string? lpPathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr AddDllDirectory(string newDirectory);

        #endregion

        public static string GetAppExeDirectory()
        {
            string? procPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(procPath))
            {
                string? dir = Path.GetDirectoryName(procPath);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return AppContext.BaseDirectory;
        }

        public static string GetRuntimesRoot()
        {
            return Path.Combine(GetAppExeDirectory(), "runtimes");
        }

        public static string GetCudaRuntimeDir() => Path.Combine(GetRuntimesRoot(), "cuda");
        public static string GetVulkanRuntimeDir() => Path.Combine(GetRuntimesRoot(), "vulkan");

        public static bool IsCudaRuntimeInstalled()
        {
            string dir = GetCudaRuntimeDir();
            bool hasCore = File.Exists(Path.Combine(dir, "sherpa-onnx-c-api.dll")) &&
                           File.Exists(Path.Combine(dir, "onnxruntime.dll")) &&
                           File.Exists(Path.Combine(dir, "onnxruntime_providers_cuda.dll"));
            if (!hasCore) return false;

            // 必须同时具备 cuBLAS + cuDNN（在 runtimes\cuda\ 绿色内置或系统 PATH 已装 CUDA Toolkit）
            bool hasGreenCuda =
                (File.Exists(Path.Combine(dir, "cublas64_13.dll")) || File.Exists(Path.Combine(dir, "cublas64_12.dll"))) &&
                File.Exists(Path.Combine(dir, "cudnn64_9.dll"));
            if (hasGreenCuda) return true;

            string? cudaPath = Environment.GetEnvironmentVariable("CUDA_PATH");
            if (!string.IsNullOrEmpty(cudaPath) && Directory.Exists(Path.Combine(cudaPath, "bin")))
                return true;

            return false;
        }

        public static bool IsVulkanRuntimeInstalled()
        {
            string dir = GetVulkanRuntimeDir();
            return File.Exists(Path.Combine(dir, "ggml-vulkan-whisper.dll")) &&
                   File.Exists(Path.Combine(dir, "whisper.dll"));
        }

        public static bool IsCudaDllActiveInCurrentProcess => cudaDllLoadedIntoProcess;

        /// <summary>
        /// 探测本机所有物理显卡（按 独立显卡 > 核显、NVIDIA > AMD/Intel、显存大 > 显存小 排序）
        /// </summary>
        public static IReadOnlyList<GpuDeviceInfo> DetectGpus(bool forceRefresh = false)
        {
            lock (InitLock)
            {
                if (cachedGpus != null && !forceRefresh)
                    return cachedGpus;

                var rawList = new List<GpuDeviceInfo>();
                int cudaCounter = 0;
                var seenLuids = new HashSet<long>();
                var realPciCounts = CountRealPciGpusFromRegistry();
                var keptPerVenDev = new Dictionary<(uint Vendor, uint Device), int>();

                try
                {
                    Guid iid = IID_IDXGIFactory1;
                    if (CreateDXGIFactory1(ref iid, out var factory) == 0 && factory != null)
                    {
                        try
                        {
                            for (uint idx = 0; idx < 32; idx++)
                            {
                                int hr = factory.EnumAdapters1(idx, out var adapter);
                                if (hr != 0 || adapter == null) break;
                                try
                                {
                                    if (adapter.GetDesc1(out var desc) != 0) continue;

                                    // 过滤软件渲染器（Microsoft Basic Render Driver）
                                    if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue;

                                    if (!seenLuids.Add(desc.AdapterLuid))
                                        continue;

                                    string name = (desc.Description ?? string.Empty).Trim();
                                    if (string.IsNullOrEmpty(name) || IsVirtualDisplayName(name))
                                        continue;

                                    var vendor = desc.VendorId switch
                                    {
                                        0x10DE => GpuVendor.Nvidia,
                                        0x1002 => GpuVendor.Amd,
                                        0x8086 => GpuVendor.Intel,
                                        _ => GpuVendor.Unknown
                                    };

                                    double vramGb = desc.DedicatedVideoMemory.ToUInt64() / (1024.0 * 1024.0 * 1024.0);
                                    if (vendor == GpuVendor.Unknown && vramGb < 0.25)
                                        continue;

                                    // 剔除 Windows IDD 虚拟显示器（Virtual Desktop / Meta / GameViewer 等）在 DXGI 中克隆出的同名幽灵适配器
                                    var key = (desc.VendorId, desc.DeviceId);
                                    int allowedCount = realPciCounts.TryGetValue(key, out int pciCnt) ? pciCnt : 1;
                                    int alreadyKept = keptPerVenDev.TryGetValue(key, out int k) ? k : 0;
                                    if (alreadyKept >= allowedCount)
                                        continue;
                                    keptPerVenDev[key] = alreadyKept + 1;

                                    bool isDiscrete = ClassifyIsDiscrete(vendor, name, vramGb);
                                    int cudaIdx = vendor == GpuVendor.Nvidia ? cudaCounter++ : -1;

                                    rawList.Add(new GpuDeviceInfo((int)idx, cudaIdx, name, vendor, isDiscrete, vramGb));
                                }
                                finally
                                {
                                    Marshal.ReleaseComObject(adapter);
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(factory);
                        }
                    }
                }
                catch { }

                // 按 独显优先 -> NVIDIA 优先 -> 显存越大越靠前 排序
                rawList.Sort((a, b) =>
                {
                    int c = b.IsDiscrete.CompareTo(a.IsDiscrete);
                    if (c != 0) return c;
                    int va = a.Vendor == GpuVendor.Nvidia ? 2 : (a.Vendor == GpuVendor.Amd ? 1 : 0);
                    int vb = b.Vendor == GpuVendor.Nvidia ? 2 : (b.Vendor == GpuVendor.Amd ? 1 : 0);
                    c = vb.CompareTo(va);
                    if (c != 0) return c;
                    return b.DedicatedVramGb.CompareTo(a.DedicatedVramGb);
                });

                cachedGpus = rawList;
                if (rawList.Any(g => g.Vendor == GpuVendor.Nvidia))
                    cachedNvidiaCudaMajor = ProbeNvidiaDriverCudaMajor();

                return cachedGpus;
            }
        }

        /// <summary>
        /// 读取 Windows 显示设备注册表（GUID_DEVCLASS_DISPLAY），统计每种真实 PCI 显卡的物理张数，
        /// 精准剔除 Virtual Desktop / Meta Virtual / GameViewer 等 IDD 虚拟屏在 DXGI 里映射出的同名幽灵适配器，
        /// 同时保留真正的多卡工作站（如双 RTX 5090）。
        /// </summary>
        private static Dictionary<(uint Vendor, uint Device), int> CountRealPciGpusFromRegistry()
        {
            var counts = new Dictionary<(uint, uint), int>();
            try
            {
                const string displayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
                using var classKey = Registry.LocalMachine.OpenSubKey(displayClassPath);
                if (classKey == null) return counts;

                var venDevRegex = new Regex(@"^pci\\ven_([0-9a-f]{4})&dev_([0-9a-f]{4})", RegexOptions.IgnoreCase);
                foreach (string subName in classKey.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit))
                        continue;
                    try
                    {
                        using var sub = classKey.OpenSubKey(subName);
                        string? matchId = sub?.GetValue("MatchingDeviceId") as string;
                        if (string.IsNullOrWhiteSpace(matchId)) continue;

                        var m = venDevRegex.Match(matchId.Trim());
                        if (!m.Success) continue;

                        uint ven = Convert.ToUInt32(m.Groups[1].Value, 16);
                        uint dev = Convert.ToUInt32(m.Groups[2].Value, 16);
                        var k = (ven, dev);
                        counts[k] = counts.TryGetValue(k, out int c) ? c + 1 : 1;
                    }
                    catch { }
                }
            }
            catch { }
            return counts;
        }

        private static bool IsVirtualDisplayName(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("microsoft basic") ||
                   n.Contains("virtual desktop") ||
                   n.Contains("meta virtual") ||
                   n.Contains("gameviewer") ||
                   n.Contains("parsec") ||
                   n.Contains("iddsample") ||
                   n.Contains("luminoncore") ||
                   n.Contains("spacedesk");
        }

        private static bool ClassifyIsDiscrete(GpuVendor vendor, string name, double vramGb)
        {
            string n = name.ToLowerInvariant();
            if (vendor == GpuVendor.Nvidia)
                return vramGb >= 1.0 || n.Contains("rtx") || n.Contains("gtx") || n.Contains("quadro") || n.Contains("tesla");

            if (vendor == GpuVendor.Amd)
            {
                if (n.Contains("radeon rx") || n.Contains("radeon pro") || n.Contains("firepro") || vramGb >= 3.5)
                    return true;
                // AMD Ryzen 内置核显通常叫 "AMD Radeon(TM) Graphics"，显存 0.5~2 GB
                return false;
            }

            if (vendor == GpuVendor.Intel)
            {
                // Intel Arc A/B 系列独显显存 >= 3.5GB；UHD/Iris Xe 为核显
                return n.Contains("arc") && vramGb >= 3.5;
            }

            return vramGb >= 3.0;
        }

        private static int ProbeNvidiaDriverCudaMajor()
        {
            try
            {
                var psi = new ProcessStartInfo("nvidia-smi")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                if (proc == null) return 12;
                string output = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit(1500);
                var m = Regex.Match(output, @"CUDA(?: UMD)? Version:\s*(\d+)\.", RegexOptions.IgnoreCase);
                if (m.Success && int.TryParse(m.Groups[1].Value, out int major))
                    return major;
            }
            catch { }
            return 12;
        }

        public static int DetectedNvidiaCudaMajor
        {
            get
            {
                DetectGpus();
                return cachedNvidiaCudaMajor;
            }
        }

        /// <summary>
        /// 解析用户选定的显卡（"Auto" 时在核显+独显共存情况下自动锁定排名第一的高性能独立显卡）
        /// </summary>
        public static GpuDeviceInfo? ResolveSelectedGpu(string? selectedGpuName)
        {
            var gpus = DetectGpus();
            if (gpus.Count == 0) return null;

            if (!string.IsNullOrWhiteSpace(selectedGpuName) &&
                !string.Equals(selectedGpuName, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                var exact = gpus.FirstOrDefault(g => string.Equals(g.Name, selectedGpuName, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }

            return gpus[0]; // 已按独显优先排好序
        }

        /// <summary>
        /// 计算当前实际应使用的推理后端："cuda" / "vulkan" / "cpu"
        /// </summary>
        public static (string Backend, GpuDeviceInfo? TargetGpu, string StatusReason) ResolveEffectiveBackend(
            string? acceleratorMode, string? selectedGpuName, string modelId)
        {
            string mode = (acceleratorMode ?? "Auto").Trim().ToLowerInvariant();
            var gpu = ResolveSelectedGpu(selectedGpuName);

            if (mode == "cpu")
                return ("cpu", null, I18n.T("纯 CPU 极速模式（0 显存）", "CPU Only (0 VRAM)"));

            if (gpu == null)
                return ("cpu", null, I18n.T("未检测到可用物理显卡，使用 CPU", "No physical GPU detected, using CPU"));

            bool wantsCuda = mode == "cuda" || (mode == "auto" && gpu.Vendor == GpuVendor.Nvidia && gpu.IsDiscrete);
            if (wantsCuda && gpu.Vendor == GpuVendor.Nvidia)
            {
                if (IsCudaRuntimeInstalled())
                {
                    if (cudaDllLoadedIntoProcess)
                        return ("cuda", gpu, $"CUDA · {gpu.Name}");
                    return ("cpu", gpu, I18n.T("CUDA 加速包已就绪，重启软件即启用 GPU", "CUDA ready — restart app to activate GPU"));
                }
                if (mode == "cuda")
                    return ("cpu", gpu, I18n.T("尚未下载 CUDA 加速包（点右侧一键安装），暂用 CPU", "CUDA runtime not installed yet, using CPU"));
            }

            bool wantsVulkan = mode == "vulkan" ||
                               (mode == "auto" && gpu.IsDiscrete && gpu.Vendor != GpuVendor.Nvidia);
            if (wantsVulkan && string.Equals(modelId, "WhisperTurbo", StringComparison.OrdinalIgnoreCase))
            {
                if (IsVulkanRuntimeInstalled())
                    return ("vulkan", gpu, $"Vulkan · {gpu.Name}");
                if (mode == "vulkan")
                    return ("cpu", gpu, I18n.T("尚未下载全卡 Vulkan 加速包，暂用 CPU", "Vulkan runtime not installed yet, using CPU"));
            }

            // 仅核显或选了不支持 Vulkan 的模型：自动用 CPU 保持最高稳定性
            if (!gpu.IsDiscrete && mode == "auto")
                return ("cpu", gpu, I18n.T($"检测到仅核显({gpu.Name})，自动优选 CPU", $"iGPU only ({gpu.Name}), CPU preferred"));

            return ("cpu", gpu, I18n.T("CPU 运行中（可下载 GPU 加速包提速）", "Running on CPU (install GPU pack for acceleration)"));
        }

        /// <summary>
        /// 必须在任何 SherpaOnnx 类型调用原生 DLL 之前尽早调用！
        /// 若已安装 CUDA 加速包且当前模式允许 CUDA，则拦截 sherpa-onnx 原生 DLL 解析指向 runtimes\cuda\。
        /// </summary>
        public static void PrepareNativeLibrariesAtStartup(string? acceleratorMode, string? selectedGpuName)
        {
            lock (InitLock)
            {
                if (resolverRegistered) return;
                resolverRegistered = true;

                string mode = (acceleratorMode ?? "Auto").Trim().ToLowerInvariant();
                if (mode == "cpu" || mode == "vulkan") return;

                var gpu = ResolveSelectedGpu(selectedGpuName);
                bool shouldLoadCuda = gpu != null && gpu.Vendor == GpuVendor.Nvidia &&
                                      (mode == "cuda" || (mode == "auto" && gpu.IsDiscrete)) &&
                                      IsCudaRuntimeInstalled();

                if (!shouldLoadCuda) return;

                string cudaDir = GetCudaRuntimeDir();
                try
                {
                    if (gpu != null && gpu.CudaIndex >= 0)
                        Environment.SetEnvironmentVariable("CUDA_VISIBLE_DEVICES", gpu.CudaIndex.ToString());

                    try { AddDllDirectory(cudaDir); } catch { }
                    SetDllDirectory(cudaDir);

                    // 预加载 CUDA 依赖链（按从底到顶顺序），确保 sherpa-onnx-c-api.dll 绑定到 CUDA 版 onnxruntime.dll 与绿色 cuBLAS/cuDNN
                    PreloadIfExists(cudaDir, "cudart64_13.dll");
                    PreloadIfExists(cudaDir, "cudart64_12.dll");
                    PreloadIfExists(cudaDir, "cublasLt64_13.dll");
                    PreloadIfExists(cudaDir, "cublas64_13.dll");
                    PreloadIfExists(cudaDir, "cublasLt64_12.dll");
                    PreloadIfExists(cudaDir, "cublas64_12.dll");
                    PreloadIfExists(cudaDir, "cudnn64_9.dll");
                    PreloadIfExists(cudaDir, "onnxruntime_providers_shared.dll");
                    PreloadIfExists(cudaDir, "onnxruntime.dll");
                    PreloadIfExists(cudaDir, "onnxruntime_providers_cuda.dll");

                    NativeLibrary.SetDllImportResolver(typeof(OfflineRecognizer).Assembly, (libName, asm, path) =>
                    {
                        string file = libName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? libName : libName + ".dll";
                        string candidate = Path.Combine(cudaDir, file);
                        if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out IntPtr handle))
                            return handle;
                        return IntPtr.Zero;
                    });

                    cudaDllLoadedIntoProcess = true;
                }
                catch
                {
                    cudaDllLoadedIntoProcess = false;
                }
            }
        }

        private static void PreloadIfExists(string dir, string fileName)
        {
            string p = Path.Combine(dir, fileName);
            if (File.Exists(p))
            {
                try { NativeLibrary.TryLoad(p, out _); } catch { }
            }
        }

        /// <summary>
        /// 一键下载并解压 NVIDIA CUDA 13.x / 12.x 加速运行时包到 runtimes\cuda\
        /// </summary>
        public static async Task DownloadAndInstallCudaRuntimeAsync(Action<string, double> onProgress, CancellationToken token = default)
        {
            int cudaMajor = DetectedNvidiaCudaMajor;
            string url = cudaMajor >= 13 ? Cuda13Url : Cuda12Url;
            string tag = cudaMajor >= 13 ? "CUDA 13.x" : "CUDA 12.x";

            string tmpDir = Path.Combine(GetRuntimesRoot(), "_tmp_cuda");
            string archivePath = Path.Combine(tmpDir, "sherpa_cuda.tar.bz2");
            string extractDir = Path.Combine(tmpDir, "extracted");
            string targetDir = GetCudaRuntimeDir();

            Directory.CreateDirectory(tmpDir);
            Directory.CreateDirectory(extractDir);
            Directory.CreateDirectory(targetDir);

            bool succeeded = false;
            try
            {
                await DownloadFileWithProgressAsync(url, archivePath,
                    pct => onProgress(I18n.T($"下载 NVIDIA {tag} 加速包 ({pct:0}%)", $"Downloading NVIDIA {tag} pack ({pct:0}%)"), pct * 0.85),
                    token);

                onProgress(I18n.T("正在解压 CUDA 核心运行库...", "Extracting CUDA libraries..."), 88);

                var psi = new ProcessStartInfo("tar.exe", $"-xjf \"{archivePath}\" -C \"{extractDir}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true
                };
                using (var proc = Process.Start(psi)!)
                {
                    await proc.WaitForExitAsync(token);
                    if (proc.ExitCode != 0)
                    {
                        string err = await proc.StandardError.ReadToEndAsync(token);
                        throw new Exception($"tar 解压失败: {err}");
                    }
                }

                // 扁平复制所有 DLL 到 runtimes\cuda\
                int copied = 0;
                foreach (string dll in Directory.EnumerateFiles(extractDir, "*.dll", SearchOption.AllDirectories))
                {
                    string dest = Path.Combine(targetDir, Path.GetFileName(dll));
                    File.Copy(dll, dest, overwrite: true);
                    copied++;
                }

                // 若本机未安装系统 CUDA Toolkit，顺带绿色提取 cuBLAS / cuDNN / cudart DLL 到 runtimes\cuda\
                if (cudaMajor >= 13 &&
                    (!File.Exists(Path.Combine(targetDir, "cublas64_13.dll")) || !File.Exists(Path.Combine(targetDir, "cudnn64_9.dll"))))
                {
                    for (int wi = 0; wi < Cuda13WheelUrls.Length; wi++)
                    {
                        string wUrl = Cuda13WheelUrls[wi];
                        string whlName = Path.GetFileName(new Uri(wUrl).LocalPath);
                        string whlPath = Path.Combine(tmpDir, whlName);
                        double basePct = 60 + wi * 12;
                        await DownloadFileWithProgressAsync(wUrl, whlPath,
                            pct => onProgress(I18n.T($"下载绿色 NVIDIA 算子库 ({wi + 1}/{Cuda13WheelUrls.Length})", $"Downloading CUDA libs ({wi + 1}/{Cuda13WheelUrls.Length})"), basePct + pct * 0.11),
                            token);
                        using var zip = ZipFile.OpenRead(whlPath);
                        foreach (var entry in zip.Entries)
                        {
                            if (entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                                entry.ExtractToFile(Path.Combine(targetDir, entry.Name), overwrite: true);
                        }
                    }
                }

                if (!IsCudaRuntimeInstalled())
                    throw new Exception($"解压完成但未找到核心 CUDA DLL (copied={copied})");

                succeeded = true;
                onProgress(I18n.T($"NVIDIA {tag} 加速包安装完成（重启软件立即生效）", $"NVIDIA {tag} installed — restart app to activate"), 100);
            }
            finally
            {
                if (succeeded)
                {
                    try { Directory.Delete(tmpDir, recursive: true); } catch { }
                }
            }
        }

        /// <summary>
        /// 一键下载并提取全品牌（AMD / Intel / NVIDIA）Vulkan GPU 运行时（仅提取 win-x64 核心 DLL）
        /// </summary>
        public static async Task DownloadAndInstallVulkanRuntimeAsync(Action<string, double> onProgress, CancellationToken token = default)
        {
            string tmpDir = Path.Combine(GetRuntimesRoot(), "_tmp_vulkan");
            string zipPath = Path.Combine(tmpDir, "whisper_vulkan.nupkg");
            string targetDir = GetVulkanRuntimeDir();

            Directory.CreateDirectory(tmpDir);
            Directory.CreateDirectory(targetDir);

            try
            {
                await DownloadFileWithProgressAsync(VulkanNupkgUrl, zipPath,
                    pct => onProgress(I18n.T($"下载全卡 Vulkan GPU 加速包 ({pct:0}%)", $"Downloading Vulkan GPU pack ({pct:0}%)"), pct * 0.88),
                    token);

                onProgress(I18n.T("正在提取 win-x64 Vulkan 驱动库...", "Extracting win-x64 Vulkan DLLs..."), 92);

                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.FullName.StartsWith("build/win-x64/", StringComparison.OrdinalIgnoreCase) &&
                            entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                        {
                            string dest = Path.Combine(targetDir, entry.Name);
                            entry.ExtractToFile(dest, overwrite: true);
                        }
                    }
                }

                if (!IsVulkanRuntimeInstalled())
                    throw new Exception("未能在 Vulkan 包中找到 ggml-vulkan-whisper.dll");

                onProgress(I18n.T("全品牌 Vulkan GPU 加速包安装完成（已就绪）", "Vulkan GPU runtime installed and ready"), 100);
            }
            finally
            {
                try { Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }

        private static async Task DownloadFileWithProgressAsync(string url, string destPath, Action<double> onPct, CancellationToken token)
        {
            await ResilientDownloader.DownloadFileAsync(url, destPath, onPct, token);
        }
    }
}
