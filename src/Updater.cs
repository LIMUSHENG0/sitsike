using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace PcLink
{
    internal sealed class UpdateInfo
    {
        internal readonly string Version, Notes, Sha256;
        internal readonly long Size;
        internal readonly byte[] Envelope;

        internal UpdateInfo(string version, string notes, string sha, long size, byte[] envelope)
        {
            Version = version;
            Notes = notes;
            Sha256 = sha;
            Size = size;
            Envelope = (byte[])envelope.Clone();
        }
    }

    internal static class Updater
    {
        static readonly string BaseUrl = Deployment.BaseUrl;
        internal static bool Enabled { get { return Deployment.IsConfigured && !String.IsNullOrWhiteSpace(UpdateKey.PublicXml); } }
        const int ManifestLimit = 32768;
        const int PackageLimit = 128 * 1024 * 1024;
        static readonly Version Installed = typeof(Updater).Assembly.GetName().Version;
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly string Cache = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sitsike-oss", "Updates");

        static Dictionary<string, object> ReadObject(byte[] bytes)
        {
            if (bytes.Length == 0 || bytes.Length > ManifestLimit) throw InvalidManifest();
            var json = new JavaScriptSerializer { MaxJsonLength = ManifestLimit, RecursionLimit = 4 };
            var result = json.DeserializeObject(Utf8.GetString(bytes)) as Dictionary<string, object>;
            if (result == null) throw InvalidManifest();
            return result;
        }

        static InvalidDataException InvalidManifest()
        {
            return new InvalidDataException("更新清单格式无效，请稍后重试。");
        }

        // Treat the outer JSON as an envelope only. Verify the exact bytes before
        // interpreting version, size, digest or any text that will be displayed.
        internal static UpdateInfo Authenticate(byte[] envelope)
        {
            try
            {
                var outer = ReadObject(envelope);
                byte[] payload = Convert.FromBase64String((string)outer["payload"]);
                byte[] signature = Convert.FromBase64String((string)outer["signature"]);
                using (var rsa = new RSACryptoServiceProvider(
                    new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
                using (var sha = SHA256.Create())
                {
                    rsa.PersistKeyInCsp = false;
                    rsa.FromXmlString(UpdateKey.PublicXml);
                    if (!rsa.PublicOnly || rsa.KeySize < 2048 || signature.Length != rsa.KeySize / 8 ||
                        !rsa.VerifyHash(sha.ComputeHash(payload), CryptoConfig.MapNameToOID("SHA256"), signature))
                        throw new InvalidDataException("更新清单签名无效，已停止更新。");
                }
                var data = ReadObject(payload);
                string version = (string)data["version"];
                string notes = (string)data["notes"];
                string hash = (string)data["sha256"];
                if ((string)data["channel"] != "stable" || (string)data["platform"] != "windows-x64" ||
                    !(data["size"] is int) || (int)data["size"] <= 0 || (int)data["size"] > PackageLimit ||
                    notes == null || notes.Length > 1000 || notes.IndexOf('\0') >= 0 ||
                    !Regex.IsMatch(version, @"\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z") ||
                    !Regex.IsMatch(hash, @"\A[0-9a-f]{64}\z"))
                    throw InvalidManifest();
                var number = new Version(version);
                if (number.Major > 65535 || number.Minor > 65535 || number.Build > 65535)
                    throw InvalidManifest();
                return new UpdateInfo(version, notes, hash, (int)data["size"], envelope);
            }
            catch (InvalidDataException) { throw; }
            catch (Exception) { throw InvalidManifest(); }
        }

        internal static bool IsNewer(UpdateInfo info, Version installed)
        {
            var offered = new Version(info.Version + ".0");
            if (offered < installed)
                throw new InvalidDataException("更新版本低于当前版本，已拒绝降级。");
            return offered > installed;
        }

        static UpdateInfo Recheck(UpdateInfo original)
        {
            UpdateInfo info = Authenticate(original.Envelope);
            if (info.Version != original.Version || info.Notes != original.Notes ||
                info.Sha256 != original.Sha256 || info.Size != original.Size || !IsNewer(info, Installed))
                throw new InvalidDataException("更新信息已变更，请重新检查更新。");
            return info;
        }

        static async Task Fetch(string endpoint, Stream target, long exactSize, IProgress<int> progress,
                                CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!Enabled) throw new InvalidDataException("当前构建未配置更新服务或签名公钥。");
            bool manifest = exactSize == 0;
            long limit = manifest ? ManifestLimit : exactSize;
            // Use the current system proxy without modifying it. No account,
            // cookies, update URL overrides or HTTP redirects are accepted.
            using (var http = new HttpClient(new HttpClientHandler {
                UseProxy = true, UseCookies = false, AllowAutoRedirect = false,
                UseDefaultCredentials = false, AutomaticDecompression = DecompressionMethods.None
            }))
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                http.Timeout = TimeSpan.FromSeconds(manifest ? 25 : 60);
                http.DefaultRequestHeaders.CacheControl = new CacheControlHeaderValue { NoCache = true };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("sitsike/" + Installed.ToString(3));
                deadline.CancelAfter(TimeSpan.FromSeconds(manifest ? 35 : 900));
                var token = deadline.Token;
                try
                {
                    using (var response = await http.GetAsync(BaseUrl + endpoint,
                        HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
                    {
                        if (response.StatusCode != HttpStatusCode.OK)
                            throw new InvalidDataException("更新服务器未返回完整文件，请稍后再试。");
                        long? length = response.Content.Headers.ContentLength;
                        if (length > limit || (!manifest && length.HasValue && length.Value != exactSize))
                            throw new InvalidDataException("更新文件大小不符，已停止下载。");
                        using (var idle = CancellationTokenSource.CreateLinkedTokenSource(token))
                        using (idle.Token.Register(response.Dispose))
                        using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            byte[] buffer = new byte[65536];
                            long total = 0;
                            int reported = -1;
                            while (true)
                            {
                                idle.CancelAfter(45000);
                                int n = await input.ReadAsync(buffer, 0, buffer.Length, idle.Token).ConfigureAwait(false);
                                idle.Token.ThrowIfCancellationRequested();
                                if (n == 0) break;
                                total += n;
                                if (total > limit) throw new InvalidDataException("更新文件超出限制。");
                                await target.WriteAsync(buffer, 0, n, token).ConfigureAwait(false);
                                int pct = (int)(99 * total / limit);
                                if (progress != null && pct != reported) { progress.Report(pct); reported = pct; }
                            }
                            if (!manifest && total != exactSize)
                                throw new InvalidDataException("安装包下载不完整，请重试。");
                        }
                    }
                }
                catch (Exception e)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (e is InvalidDataException) throw;
                    throw new IOException(manifest ? "无法检查更新，请检查网络、证书和系统时间。" :
                        "下载中断，请检查网络和磁盘空间后重试。");
                }
            }
        }

        internal static async Task<UpdateInfo> Check(CancellationToken ct)
        {
            using (var body = new MemoryStream())
            {
                await Fetch("update/stable.json", body, 0, null, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                UpdateInfo info = Authenticate(body.ToArray());
                return IsNewer(info, Installed) ? info : null;
            }
        }

        internal static void VerifyInstaller(UpdateInfo info, Stream file)
        {
            using (var sha = SHA256.Create())
            {
                if (file.Length != info.Size || file.Position != 0 ||
                    BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant() != info.Sha256)
                    throw new InvalidDataException("安装包校验失败，已停止更新。请重新下载。");
            }
        }

        static void RejectRedirection(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新路径无效，已停止更新。");
        }

        static string Destination(UpdateInfo info)
        {
            var parent = Path.GetDirectoryName(Cache);
            Directory.CreateDirectory(parent);
            RejectRedirection(parent);
            Directory.CreateDirectory(Cache);
            RejectRedirection(Cache);
            return Path.Combine(Cache, "sitsike-" + info.Version + "-" + info.Sha256 + ".exe");
        }

        static void DeleteIncomplete(string file)
        {
            try { File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static async Task<string> Download(UpdateInfo original, IProgress<int> percent, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var info = Recheck(original);
            string path = Destination(info);
            if (File.Exists(path))
            {
                RejectRedirection(path);
                try
                {
                    await Task.Run(delegate {
                        using (var f = File.OpenRead(path)) VerifyInstaller(info, f);
                    }, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (percent != null) percent.Report(100);
                    return path;
                }
                catch (InvalidDataException) { DeleteIncomplete(path); }
            }
            string temporary = Path.Combine(Cache, Guid.NewGuid().ToString("N") + ".partial");
            bool created = false;
            try
            {
                using (var f = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    created = true;
                    await Fetch("download/sitsike-Setup.exe?v=" + info.Version, f, info.Size, percent, ct)
                        .ConfigureAwait(false);
                    f.Position = 0;
                    VerifyInstaller(info, f);
                }
                ct.ThrowIfCancellationRequested();
                File.Move(temporary, path);
                created = false;
                if (percent != null) percent.Report(100);
                return path;
            }
            finally { if (created) DeleteIncomplete(temporary); }
        }

        internal static void Launch(UpdateInfo original, string path)
        {
            using (var identity = WindowsIdentity.GetCurrent())
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("请退出后以普通用户身份打开 sitsike，再安装更新。");
            var info = Recheck(original);
            if (!String.Equals(path, Destination(info), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装路径不匹配，请重新下载。");
            RejectRedirection(path);
            try
            {
                // Deny other writers and replacements through CreateProcess.
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    VerifyInstaller(info, f);
                    using (var child = Process.Start(new ProcessStartInfo(path) {
                        UseShellExecute = false, WorkingDirectory = Cache
                    }))
                        if (child == null) throw new InvalidOperationException("未能启动安装程序。");
                }
            }
            catch (InvalidDataException) { DeleteIncomplete(path); throw; }
        }
    }
}
