using System;
using System.IO;
using SuixinNotepad.Core;
using Xunit;

namespace SuixinNotepad.Tests
{
    /// <summary>清单中的 SHA-256 与安装包来自同一处，只有来源可信时校验才有意义，所以更新地址和安装包位置都要受限。</summary>
    public class UpdateServiceTests
    {
        [Theory]
        [InlineData("http://example.com/updates")]
        [InlineData("updates")]
        [InlineData("https://")]
        [InlineData(" ")]
        [InlineData(@"D:updates")]
        [InlineData(@"\updates")]
        [InlineData(@"\\server")]
        [InlineData(@"D:\up|dates")]
        public void 不安全或不完整的更新地址被拒绝(string source)
        {
            Assert.NotNull(UpdateService.ValidateSource(source));
            Assert.Throws<UpdateException>(() => UpdateService.Check(source));
        }

        [Theory]
        [InlineData("https://example.com/updates")]
        [InlineData(@"\\server\share\updates")]
        [InlineData(@"D:\updates")]
        public void 合法的更新地址通过检查(string source)
        {
            Assert.Null(UpdateService.ValidateSource(source));
        }

        private static string WriteManifest(TempDir temp, string version, string file, string? sha256 = null)
        {
            File.WriteAllText(temp.File(UpdateService.ManifestName),
                "{\"version\":\"" + version + "\",\"file\":\"" + file.Replace("\\", "\\\\") + "\",\"sha256\":\"" +
                (sha256 ?? new string('0', 64)) + "\"}");
            return temp.Path;
        }

        [Theory]
        [InlineData("99.0.0", @"..\evil.exe")]
        [InlineData("99.0.0", @"C:\evil.exe")]
        [InlineData("99.0.0", "http://example.com/setup.exe")]
        [InlineData("99.0.0.1", "setup.exe")]
        [InlineData("99.0", "setup.exe")]
        [InlineData("abc", "setup.exe")]
        [InlineData("99.0.0", "")]
        public void 文件夹清单中的无效内容被拒绝(string version, string file)
        {
            using (var temp = new TempDir())
            {
                string source = WriteManifest(temp, version, file);
                Assert.Throws<UpdateException>(() => UpdateService.Check(source));
            }
        }

        [Fact]
        public void 文件夹清单中的安装包与清单放在一起()
        {
            using (var temp = new TempDir())
            {
                string source = WriteManifest(temp, "99.0.0", "setup.exe");
                UpdateInfo? info = UpdateService.Check(source);
                Assert.NotNull(info);
                Assert.Equal(temp.File("setup.exe"), info!.SetupLocation);
            }
        }

        [Fact]
        public void 更新清单提前拒绝无效校验值()
        {
            using (var temp = new TempDir())
            {
                string source = WriteManifest(temp, "99.0.0", "setup.exe", new string('z', 64));
                Assert.Throws<UpdateException>(() => UpdateService.Check(source));
            }
        }

        [Fact]
        public void 可以用名称以Json结尾的目录存放更新清单()
        {
            using (var temp = new TempDir())
            {
                string source = temp.File("updates.json");
                Directory.CreateDirectory(source);
                File.Copy(Path.Combine(WriteManifest(temp, "99.0.0", "setup.exe"), UpdateService.ManifestName),
                    Path.Combine(source, UpdateService.ManifestName));

                UpdateInfo? info = UpdateService.Check(source);

                Assert.Equal(Path.Combine(source, "setup.exe"), info?.SetupLocation);
            }
        }

        [Fact]
        public void 下载成功后只清理本程序旧安装包()
        {
            using (var temp = new TempDir())
            {
                string target = temp.File("downloads");
                Directory.CreateDirectory(target);
                string old = Path.Combine(target, "SuixinNotepad-Setup-98.0.0.exe");
                string unrelated = Path.Combine(target, "other.exe");
                File.WriteAllBytes(old, new byte[] { 1 });
                File.WriteAllBytes(unrelated, new byte[] { 2 });
                string source = temp.File("setup.exe");
                byte[] contents = { 3, 4 };
                File.WriteAllBytes(source, contents);
                var update = new UpdateInfo(new Version(99, 0, 0), source, UpdateService.Sha256Hex(contents));

                string downloaded = UpdateService.Download(update, target);

                Assert.Equal(contents, File.ReadAllBytes(downloaded));
                Assert.False(File.Exists(old));
                Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(unrelated));
            }
        }

        [Fact]
        public void 安装包无法替换时保留已有下载()
        {
            using (var temp = new TempDir())
            {
                string target = temp.File("downloads");
                Directory.CreateDirectory(target);
                string existing = Path.Combine(target, "SuixinNotepad-Setup-99.0.0.exe");
                string old = Path.Combine(target, "SuixinNotepad-Setup-98.0.0.exe");
                File.WriteAllBytes(existing, new byte[] { 1 });
                File.WriteAllBytes(old, new byte[] { 2 });
                string source = temp.File("setup.exe");
                byte[] contents = { 3, 4 };
                File.WriteAllBytes(source, contents);
                var update = new UpdateInfo(new Version(99, 0, 0), source, UpdateService.Sha256Hex(contents));

                using (File.OpenRead(existing))
                    Assert.Throws<UpdateException>(() => UpdateService.Download(update, target));

                Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(existing));
                Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(old));
                Assert.Empty(Directory.GetFiles(target, "*.tmp"));
            }
        }
    }
}
