using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace SuixinNotepad.Core
{
    /// <summary>更新清单 latest.json，由 build.ps1 随安装包一起生成。</summary>
    [DataContract]
    internal sealed class UpdateManifest
    {
        [DataMember(Name = "version")] public string Version { get; set; } = "";

        /// <summary>安装包文件名，相对 latest.json 所在位置。</summary>
        [DataMember(Name = "file")] public string File { get; set; } = "";

        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
    }

    internal sealed class UpdateInfo
    {
        public UpdateInfo(Version version, string setupLocation, string sha256)
        {
            Version = version;
            SetupLocation = setupLocation;
            Sha256 = sha256;
        }

        public Version Version { get; }
        public string SetupLocation { get; }
        public string Sha256 { get; }
    }

    /// <summary>检查或下载更新失败。Message 可以直接展示给用户。</summary>
    internal sealed class UpdateException : Exception
    {
        public UpdateException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>
    /// 从更新地址检查并下载新版安装包。更新地址可以是 https 网址，也可以是本地或共享文件夹，
    /// 其中放置 build.ps1 生成的 latest.json 和安装包。
    /// 清单里的 SHA-256 与安装包来自同一个地方，只能发现传输损坏，防不了篡改，
    /// 所以网址只接受 https，由 TLS 保证来源。
    /// </summary>
    internal static class UpdateService
    {
        public const string ManifestName = "latest.json";
        private const string SetupPrefix = "SuixinNotepad-Setup-";
        private const int MaxRedirects = 10;
        private const int MaxManifestSize = 128 * 1024;
        private const int MaxSetupSize = 64 * 1024 * 1024;

        static UpdateService()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        public static Version CurrentVersion
        {
            get
            {
                Version v = Assembly.GetExecutingAssembly().GetName().Version!;
                return new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
            }
        }

        /// <summary>检查更新地址是否可用；不可用时返回原因。</summary>
        public static string? ValidateSource(string source)
        {
            string s = source.Trim();
            if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                return "更新地址不能使用 http，请改用 https 网址或文件夹路径。";
            if (IsWeb(s)) return Uri.IsWellFormedUriString(s, UriKind.Absolute) ? null : "更新地址不是有效的网址。";
            if (!IsAbsoluteFilePath(s)) return "请填写完整的文件夹路径或 https 网址。";

            try
            {
                Path.GetFullPath(s);
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return "更新地址不是有效的文件夹或清单路径。";
            }
        }

        /// <summary>读取更新清单。有更新时返回 UpdateInfo，否则返回 null。</summary>
        public static UpdateInfo? Check(string source)
        {
            string? invalid = ValidateSource(source);
            if (invalid != null) throw new UpdateException(invalid);

            string manifestLocation = ResolveManifest(source.Trim());
            UpdateManifest manifest;
            try
            {
                manifest = JsonFile.Deserialize<UpdateManifest>(ReadBytes(manifestLocation, MaxManifestSize));
            }
            catch (SerializationException ex)
            {
                throw new UpdateException("更新清单格式不正确：" + ex.Message, ex);
            }

            if (!TryParseVersion(manifest.Version, out Version latest))
                throw new UpdateException("更新清单中的版本号无效：" + manifest.Version);
            if (string.IsNullOrWhiteSpace(manifest.File) || string.IsNullOrWhiteSpace(manifest.Sha256))
                throw new UpdateException("更新清单缺少安装包信息。");

            string sha256 = manifest.Sha256.Trim();
            if (sha256.Length != 64 || !Array.TrueForAll(sha256.ToCharArray(), Uri.IsHexDigit))
                throw new UpdateException("更新清单中的 SHA-256 无效。");
            string setupLocation = Combine(manifestLocation, manifest.File.Trim());
            if (latest <= CurrentVersion) return null;
            return new UpdateInfo(latest, setupLocation, sha256);
        }

        /// <summary>下载安装包并校验 SHA-256，返回本地路径。</summary>
        public static string Download(UpdateInfo info, string targetDir)
        {
            byte[] bytes = ReadBytes(info.SetupLocation, MaxSetupSize);
            string actual = Sha256Hex(bytes);
            if (!string.Equals(actual, info.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("安装包校验失败，文件可能不完整或被篡改。");

            try
            {
                Directory.CreateDirectory(targetDir);
                string path = Path.Combine(targetDir, SetupPrefix + info.Version + ".exe");
                SaveSetup(path, bytes);
                CleanupOldSetups(targetDir, path);
                return path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new UpdateException("无法保存安装包：" + ex.Message, ex);
            }
        }

        private static void SaveSetup(string path, byte[] bytes)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (created) TryDeleteSetup(temp);
            }
        }

        private static void CleanupOldSetups(string directory, string current)
        {
            // 新安装包已保存，正在使用的旧安装包可等下次再清理。
            try
            {
                foreach (string old in Directory.EnumerateFiles(directory, SetupPrefix + "*.exe"))
                {
                    if (string.Equals(old, current, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(Path.GetExtension(old), ".exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileNameWithoutExtension(old);
                    if (!name.StartsWith(SetupPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string suffix = name.Substring(SetupPrefix.Length);
                    if (TryParseVersion(suffix, out Version version) && suffix == version.ToString()) TryDeleteSetup(old);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        private static void TryDeleteSetup(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
        }

        private static bool TryParseVersion(string? value, out Version version)
        {
            version = null!;
            if (value == null || !Version.TryParse(value, out Version? parsed) || parsed == null || parsed.Build < 0 || parsed.Revision >= 0)
                return false;
            version = parsed;
            return true;
        }

        public static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static bool IsWeb(string location) =>
            location.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        private static bool IsAbsoluteFilePath(string location)
        {
            string path = location.Replace('/', '\\');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path.Substring(8);
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);

            if (path.StartsWith(@"\\", StringComparison.Ordinal))
            {
                int share = path.IndexOf('\\', 2) + 1;
                return share > 3 && share < path.Length && path[share] != '\\' && !path.StartsWith(@"\\.\", StringComparison.Ordinal);
            }
            return path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == '\\';
        }

        private static string ResolveManifest(string source)
        {
            if (IsWeb(source))
            {
                var url = new UriBuilder(source);
                if (!url.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    url.Path = url.Path.TrimEnd('/') + "/" + ManifestName;
                return url.Uri.AbsoluteUri;
            }
            if (source.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && !Directory.Exists(source)) return source;
            return Path.Combine(source, ManifestName);
        }

        /// <summary>安装包位置。清单在网上时安装包也必须走 https；清单在文件夹中时安装包只能是同一文件夹中的文件名。</summary>
        private static string Combine(string manifestLocation, string file)
        {
            if (IsWeb(manifestLocation))
            {
                Uri resolved;
                try
                {
                    resolved = new Uri(new Uri(manifestLocation), file);
                }
                catch (UriFormatException ex)
                {
                    throw new UpdateException("更新清单中的安装包地址无效：" + file, ex);
                }
                if (resolved.Scheme != Uri.UriSchemeHttps) throw new UpdateException("更新清单中的安装包地址必须使用 https：" + file);
                return resolved.AbsoluteUri;
            }
            if (file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file == "." || file == "..")
                throw new UpdateException("更新清单中的安装包必须与清单放在同一文件夹：" + file);
            return Path.Combine(Path.GetDirectoryName(manifestLocation)!, file);
        }

        private static byte[] ReadBytes(string location, int maxSize)
        {
            try
            {
                if (IsWeb(location)) return ReadHttps(new Uri(location), maxSize);
                using (var file = File.OpenRead(location)) return ReadBounded(file, file.Length, maxSize);
            }
            catch (Exception ex) when (ex is WebException || ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is ArgumentException || ex is NotSupportedException || ex is UriFormatException)
            {
                throw new UpdateException("无法读取“" + location + "”：" + ex.Message, ex);
            }
        }

        private static byte[] ReadHttps(Uri location, int maxSize)
        {
            for (int redirects = 0; redirects <= MaxRedirects; redirects++)
            {
                var request = (HttpWebRequest)WebRequest.Create(location);
                request.AllowAutoRedirect = false;
                request.UserAgent = "SuixinNotepad/" + CurrentVersion;
                request.Timeout = 15000;
                request.ReadWriteTimeout = 30000;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode == HttpStatusCode.OK)
                        return ReadBounded(response.GetResponseStream(), response.ContentLength, maxSize);

                    string? redirected = response.Headers[HttpResponseHeader.Location];
                    if ((int)response.StatusCode < 300 || (int)response.StatusCode >= 400 || string.IsNullOrWhiteSpace(redirected))
                        throw new UpdateException("更新服务器返回了意外的状态码：" + (int)response.StatusCode);
                    if (!Uri.TryCreate(location, redirected, out Uri? next) || next == null || next.Scheme != Uri.UriSchemeHttps)
                        throw new UpdateException("更新重定向地址必须使用有效的 https 网址。");
                    location = next;
                }
            }
            throw new UpdateException("更新地址重定向次数过多。");
        }

        private static byte[] ReadBounded(Stream source, long declaredSize, int maxSize)
        {
            if (declaredSize > maxSize) throw new UpdateException("更新文件超过大小限制。");
            var buffer = new byte[8192];
            using (var bytes = new MemoryStream())
            {
                int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (bytes.Length + count > maxSize) throw new UpdateException("更新文件超过大小限制。");
                    bytes.Write(buffer, 0, count);
                }
                return bytes.ToArray();
            }
        }
    }
}
