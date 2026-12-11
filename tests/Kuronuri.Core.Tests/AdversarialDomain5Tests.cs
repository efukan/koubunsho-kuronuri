using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Kuronuri.Core.Pdfium;
using Kuronuri.Core.Settings;
using Xunit;

namespace Kuronuri.Core.Tests
{
    /// <summary>Domain 5 security &amp; supply-chain tests: pinned pdfium.dll, DLL search paths, default settings sync, and binary metadata hygiene.</summary>
    public sealed class AdversarialDomain5Tests
    {
        private const long ExpectedPdfiumBytes = 7830016;
        private const string ExpectedPdfiumSha256 = "ba884cc5c6f2c3cd7c2ecca9dce36c2e341f78eb586abd691a2bbc017aa9871e";

        private static string? FindRepoRoot()
        {
            string? dir = Path.GetDirectoryName(typeof(AdversarialDomain5Tests).Assembly.Location);
            for (int i = 0; i < 8 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(dir, "Kuronuri.sln"))) return dir;
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        [Fact]
        public void PinnedPdfiumDll_MatchesExpectedSizeAndSha256()
        {
            string dir = Path.GetDirectoryName(typeof(PdfiumLibrary).Assembly.Location)!;
            string dll = Path.Combine(dir, "pdfium.dll");
            Assert.True(File.Exists(dll), "pdfium.dll not found next to Kuronuri.Core.dll");
            var info = new FileInfo(dll);
            Assert.Equal(ExpectedPdfiumBytes, info.Length);
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(dll))
            {
                string actual = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                Assert.Equal(ExpectedPdfiumSha256, actual);
            }
        }

        [Fact]
        public void SystemDllPInvokes_InCore_RestrictSearchPathToSystem32()
        {
            string[] systemDlls = { "kernel32", "user32", "gdi32", "shell32", "dwmapi", "advapi32", "ole32", "comdlg32", "shlwapi" };
            var asm = typeof(PdfiumLibrary).Assembly;
            int checkedCount = 0;
            foreach (var type in asm.GetTypes())
            {
                foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    var dllImport = m.GetCustomAttribute<DllImportAttribute>();
                    if (dllImport == null) continue;
                    string dllName = Path.GetFileNameWithoutExtension(dllImport.Value).ToLowerInvariant();
                    if (!systemDlls.Contains(dllName)) continue;
                    var searchAttr = m.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>();
                    Assert.NotNull(searchAttr);
                    Assert.Equal(DllImportSearchPath.System32, searchAttr!.Paths);
                    checkedCount++;
                }
            }
            Assert.True(checkedCount >= 4, "expected at least 4 system-DLL P/Invokes in Kuronuri.Core");
        }

        [Fact]
        public void DefaultSettingsJson_MatchesBuiltInAppSettingsDefaults()
        {
            string? root = FindRepoRoot();
            Assert.NotNull(root);
            string jsonPath = Path.Combine(root!, "docs", "settings.default.json");
            Assert.True(File.Exists(jsonPath));

            var fromFile = AppSettings.Parse(File.ReadAllBytes(jsonPath));
            var builtIn = new AppSettings();

            Assert.Equal(builtIn.ExportDpi, fromFile.ExportDpi);
            Assert.Equal(builtIn.PrintDpi, fromFile.PrintDpi);
            Assert.Equal(builtIn.JpegQuality, fromFile.JpegQuality);
            Assert.Equal(builtIn.DefaultStyle, fromFile.DefaultStyle);
            Assert.Equal(builtIn.Theme, fromFile.Theme);
            Assert.Equal(builtIn.CommandBar, fromFile.CommandBar);
            Assert.Equal(builtIn.BrushWidthsMm, fromFile.BrushWidthsMm);
            Assert.Equal(builtIn.Reasons.Select(r => (r.Code, r.Label)), fromFile.Reasons.Select(r => (r.Code, r.Label)));
            Assert.Null(fromFile.Window);
        }

#if !DEBUG
        [Fact]
        public void ReleaseProductBinaries_DoNotEmbedLocalPdbPaths()
        {
            string coreDll = typeof(PdfiumLibrary).Assembly.Location;
            AssertNoLocalPdbPath(coreDll);

            string? root = FindRepoRoot();
            if (root != null)
            {
                string appExe = Path.Combine(root, "src", "Kuronuri.App", "bin", "Release", "Kuronuri.exe");
                if (File.Exists(appExe)) AssertNoLocalPdbPath(appExe);
            }
        }

        private static void AssertNoLocalPdbPath(string binaryPath)
        {
            byte[] bytes = File.ReadAllBytes(binaryPath);
            string ascii = Encoding.ASCII.GetString(bytes);
            Assert.DoesNotMatch(@"[A-Za-z]:\\[^\x00-\x1F""<>|]{1,200}\.pdb", ascii);
        }
#endif
    }
}
