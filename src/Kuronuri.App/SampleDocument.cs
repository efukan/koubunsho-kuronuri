using System.IO;

namespace Kuronuri.App
{
    /// <summary>
    /// The practice PDF embedded in the executable (ARCHITECTURE §11.12, built by tools/make-sample.py). Its content is
    /// fictional. It is read from the assembly into memory and never written anywhere unless the user saves a review PDF.
    /// </summary>
    internal static class SampleDocument
    {
        public const string DisplayName = "練習用サンプル.pdf";

        /// <summary>A fresh copy of the embedded bytes, or null when the resource is missing.</summary>
        public static byte[]? Read()
        {
            using (var s = typeof(SampleDocument).Assembly.GetManifestResourceStream("sample.pdf"))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }
    }
}
