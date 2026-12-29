using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;

namespace LiveCaptionsTranslator.utils
{
    /// <summary>
    /// 工业级多源断点续传下载器：
    /// 1. 自动为 HuggingFace / GitHub 生成镜像与官方源互备列表；
    /// 2. 支持 Range 断点续传、TLS 1.2/1.3、失败指数退避重试；
    /// 3. 若 .NET SocketsHttpHandler 遇本机代理/杀软 HTTPS 拦截或 SSL 吊销检查异常，自动回退 Windows 原生 curl.exe（Schannel + --ssl-no-revoke）兜底。
    /// </summary>
    public static class ResilientDownloader
    {
        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 15,
                ConnectTimeout = TimeSpan.FromSeconds(15),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                UseProxy = true,
                SslOptions =
                {
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck
                }
            };
            var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMinutes(30)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ShunSheng/2.1");
            return client;
        }

        /// <summary>
        /// 为常见托管域名自动构建多源候选列表（官方源 <-> 国内镜像自动互备）
        /// </summary>
        public static List<string> BuildCandidateUrls(string primaryUrl)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(primaryUrl)) return list;

            void AddUnique(string u)
            {
                if (!list.Contains(u, StringComparer.OrdinalIgnoreCase))
                    list.Add(u);
            }

            AddUnique(primaryUrl);

            if (primaryUrl.StartsWith("https://hf-mirror.com/", StringComparison.OrdinalIgnoreCase))
            {
                AddUnique("https://huggingface.co/" + primaryUrl.Substring("https://hf-mirror.com/".Length));
            }
            else if (primaryUrl.StartsWith("https://huggingface.co/", StringComparison.OrdinalIgnoreCase))
            {
                AddUnique("https://hf-mirror.com/" + primaryUrl.Substring("https://huggingface.co/".Length));
            }
            else if (primaryUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
            {
                AddUnique("https://ghfast.top/" + primaryUrl);
                AddUnique("https://gh-proxy.com/" + primaryUrl);
            }
            else if (primaryUrl.StartsWith("https://pypi.tuna.tsinghua.edu.cn/", StringComparison.OrdinalIgnoreCase))
            {
                AddUnique("https://files.pythonhosted.org/" + primaryUrl.Substring("https://pypi.tuna.tsinghua.edu.cn/".Length));
            }

            return list;
        }

        public static async Task DownloadFileAsync(
            string primaryUrl,
            string destPath,
            Action<double> onPct,
            CancellationToken token = default)
        {
            var candidates = BuildCandidateUrls(primaryUrl);
            string tmpPath = destPath + ".part";
            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            Exception? lastEx = null;

            // 阶段 1：.NET HttpClient 多源 + 断点续传 + 自动重试
            using (var client = CreateClient())
            {
                foreach (string url in candidates)
                {
                    for (int attempt = 1; attempt <= 2; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            await DownloadViaHttpClientAsync(client, url, tmpPath, onPct, token);
                            PromoteTempFile(tmpPath, destPath);
                            onPct(100);
                            return;
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            lastEx = ex;
                            if (attempt < 2)
                                await Task.Delay(700 * attempt, token);
                        }
                    }
                }
            }

            // 阶段 2：自动回退 Windows 系统自带 curl.exe（走 Schannel + --ssl-no-revoke + -C - 断点续传）
            foreach (string url in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await DownloadViaCurlAsync(url, tmpPath, onPct, token);
                    if (File.Exists(tmpPath) && new FileInfo(tmpPath).Length > 0)
                    {
                        PromoteTempFile(tmpPath, destPath);
                        onPct(100);
                        return;
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                }
            }

            throw new Exception(FormatFriendlyError(lastEx));
        }

        private static async Task DownloadViaHttpClientAsync(
            HttpClient client,
            string url,
            string tmpPath,
            Action<double> onPct,
            CancellationToken token)
        {
            long existingBytes = File.Exists(tmpPath) ? new FileInfo(tmpPath).Length : 0;

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (existingBytes > 0)
                req.Headers.Range = new RangeHeaderValue(existingBytes, null);

            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token);

            // 若服务端拒绝 Range（416 表示可能已下完或损坏，直接重下）
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                try { File.Delete(tmpPath); } catch { }
                existingBytes = 0;
                using var retryResp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
                retryResp.EnsureSuccessStatusCode();
                await StreamToFileAsync(retryResp, tmpPath, 0, onPct, token);
                return;
            }

            resp.EnsureSuccessStatusCode();

            bool isPartial = resp.StatusCode == HttpStatusCode.PartialContent;
            long startOffset = isPartial ? existingBytes : 0;
            await StreamToFileAsync(resp, tmpPath, startOffset, onPct, token);
        }

        private static async Task StreamToFileAsync(
            HttpResponseMessage resp,
            string tmpPath,
            long startOffset,
            Action<double> onPct,
            CancellationToken token)
        {
            long contentLen = resp.Content.Headers.ContentLength ?? -1;
            long totalBytes = contentLen > 0 ? startOffset + contentLen : -1;

            FileMode mode = startOffset > 0 ? FileMode.Append : FileMode.Create;
            await using var netStream = await resp.Content.ReadAsStreamAsync(token);
            await using var fs = new FileStream(tmpPath, mode, FileAccess.Write, FileShare.Read, 81920, true);

            byte[] buf = new byte[81920];
            long downloaded = startOffset;
            int read;
            long lastReport = 0;

            while ((read = await netStream.ReadAsync(buf, token)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, read), token);
                downloaded += read;
                long now = Environment.TickCount64;
                if (totalBytes > 0 && now - lastReport >= 150)
                {
                    lastReport = now;
                    onPct(Math.Clamp(downloaded * 100.0 / totalBytes, 0, 99.5));
                }
            }

            if (downloaded <= 0)
                throw new IOException("服务端返回空内容");
            if (totalBytes > 0 && downloaded < totalBytes)
                throw new IOException($"连接提前中断（已下载 {downloaded}/{totalBytes} 字节）");
        }

        private static async Task DownloadViaCurlAsync(
            string url,
            string tmpPath,
            Action<double> onPct,
            CancellationToken token)
        {
            var psi = new ProcessStartInfo("curl.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("-L");
            psi.ArgumentList.Add("--ssl-no-revoke");
            psi.ArgumentList.Add("--connect-timeout");
            psi.ArgumentList.Add("15");
            psi.ArgumentList.Add("--retry");
            psi.ArgumentList.Add("2");
            psi.ArgumentList.Add("--retry-delay");
            psi.ArgumentList.Add("1");
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add("-");
            psi.ArgumentList.Add("-#");
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(tmpPath);
            psi.ArgumentList.Add(url);

            using var proc = Process.Start(psi) ?? throw new Exception("无法启动系统 curl.exe");
            using var reg = token.Register(() =>
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            });

            string lastErrLine = string.Empty;
            var stderrTask = Task.Run(async () =>
            {
                char[] buf = new char[256];
                var sb = new System.Text.StringBuilder();
                int n;
                while ((n = await proc.StandardError.ReadAsync(buf, 0, buf.Length)) > 0)
                {
                    string chunk = new string(buf, 0, n);
                    sb.Append(chunk);
                    // 解析 curl -# 输出的百分比（例如 "### 42.3%"）
                    int pctIdx = chunk.LastIndexOf('%');
                    if (pctIdx > 0)
                    {
                        int start = pctIdx - 1;
                        while (start >= 0 && (char.IsDigit(chunk[start]) || chunk[start] == '.'))
                            start--;
                        if (double.TryParse(chunk.Substring(start + 1, pctIdx - start - 1),
                                System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture, out double pct))
                        {
                            onPct(Math.Clamp(pct, 0, 99.5));
                        }
                    }
                    string trimmed = chunk.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && !trimmed.Contains('#'))
                        lastErrLine = trimmed;
                }
            }, token);

            await proc.WaitForExitAsync(token);
            try { await stderrTask; } catch { }

            if (proc.ExitCode != 0)
                throw new Exception($"curl 下载失败 (code={proc.ExitCode}): {lastErrLine}");
        }

        private static void PromoteTempFile(string tmpPath, string destPath)
        {
            if (File.Exists(destPath))
                File.Delete(destPath);
            File.Move(tmpPath, destPath);
        }

        public static string FormatFriendlyError(Exception? ex)
        {
            if (ex == null) return "网络连接失败，请稍后重试";

            // 展开到最深层的真实异常，避免出现无意义的 "see inner exception"
            Exception leaf = ex;
            while (leaf.InnerException != null)
                leaf = leaf.InnerException;

            string msg = leaf.Message;
            if (msg.Contains("强迫关闭") || msg.Contains("forcibly closed") || msg.Contains("EOF") || msg.Contains("SSL"))
                return $"SSL/网络连接被重置（{msg}），请检查代理或重试";
            return msg;
        }
    }
}
