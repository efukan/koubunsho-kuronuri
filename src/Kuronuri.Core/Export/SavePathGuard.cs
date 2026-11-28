using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Kuronuri.Core.Export
{
    /// <summary>The destination is the original PDF or the review PDF that is currently open. Carries no path.</summary>
    public sealed class ForbiddenDestinationException : Exception
    {
        public ForbiddenDestinationException() : base("destination is a file that must not be overwritten") { }
    }

    /// <summary>Content identity (length + lowercase SHA-256 hex) of an original file that must never be overwritten.</summary>
    public readonly record struct FileSignature(long Length, string Sha256);

    /// <summary>
    /// Destination rules shared by every save (ARCHITECTURE §7.2, §9.3): never write over the original or the open
    /// review PDF (compared by normalized path, by NTFS file identity so that 8.3 names, different spellings or hard
    /// links are caught too, and optionally by exact original content hash so an original is still protected even when
    /// opened via a review PDF); write "&lt;dest&gt;.part" next to the destination and rename at the end.
    /// </summary>
    public static class SavePathGuard
    {
        public const string PartSuffix = ".part";

        public static string PartPath(string destPath) => destPath + PartSuffix;

        public static bool IsAllowed(string destPath, IEnumerable<string> forbiddenPaths, FileSignature? originalSignature = null)
        {
            if (string.IsNullOrWhiteSpace(destPath)) return false;
            if (!TryNormalize(destPath, out string dest) || !TryNormalize(PartPath(destPath), out string part)) return false;
            if (forbiddenPaths != null)
            {
                foreach (var f in forbiddenPaths)
                {
                    if (string.IsNullOrWhiteSpace(f)) continue;
                    if (TryNormalize(f, out string nf) &&
                        (string.Equals(nf, dest, StringComparison.OrdinalIgnoreCase) || string.Equals(nf, part, StringComparison.OrdinalIgnoreCase)))
                        return false;
                    if (SameFile(destPath, f) || SameFile(PartPath(destPath), f)) return false;
                }
            }
            if (originalSignature is { Length: > 0, Sha256: { Length: > 0 } } sig)
            {
                if (MatchesSignature(destPath, sig) || MatchesSignature(PartPath(destPath), sig)) return false;
            }
            return true;
        }

        public static void EnsureAllowed(string destPath, IEnumerable<string> forbiddenPaths, FileSignature? originalSignature = null)
        {
            if (!IsAllowed(destPath, forbiddenPaths, originalSignature)) throw new ForbiddenDestinationException();
        }

        private static bool TryNormalize(string p, out string normalized)
        {
            normalized = "";
            try
            {
                normalized = Path.GetFullPath(p).TrimEnd('\\', '/');
                return normalized.Length > 0;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return false;
            }
        }

        private static bool MatchesSignature(string path, FileSignature sig)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length != sig.Length) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                using (var sha = SHA256.Create())
                {
                    if (fs.Length != sig.Length) return false;
                    string hex = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
                    return string.Equals(hex, sig.Sha256, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException || e is PathTooLongException)
            {
                return false;
            }
        }

        /// <summary>Moves the finished .part over the destination (replacing an existing file).</summary>
        public static void ReplaceWithPart(string partPath, string destPath)
        {
            if (File.Exists(destPath)) File.Replace(partPath, destPath, null, true);
            else File.Move(partPath, destPath);
        }

        public static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ---- file identity (volume serial + file index)

        private const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [DllImport("kernel32", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

        private static bool TryIdentity(string path, out (uint Vol, uint Hi, uint Lo) id)
        {
            id = default;
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                // dwDesiredAccess = 0 opens a metadata-only handle that succeeds even when another process holds an exclusive lock.
                using (var h = CreateFileW(path, 0, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero))
                {
                    if (h.IsInvalid) return false;
                    if (!GetFileInformationByHandle(h, out var info)) return false;
                    id = (info.VolumeSerialNumber, info.FileIndexHigh, info.FileIndexLow);
                    return true;
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException) { return false; }
        }

        public static bool SameFile(string a, string b) =>
            TryIdentity(a, out var x) && TryIdentity(b, out var y) && x == y;
    }
}
