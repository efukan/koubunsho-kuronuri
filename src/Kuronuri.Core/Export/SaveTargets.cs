using System.IO;

namespace Kuronuri.Core.Export
{
    /// <summary>
    /// Keeps the two kinds of output apart (ARCHITECTURE §9.3): a review PDF holds the whole original, so it must never
    /// sit where a file that gets handed out is expected.
    /// </summary>
    public static class SaveTargets
    {
        private const string DisclosureMark = "開示用";
        private const string ReviewMark = "庁内確認用";

        private static string Stem(string path) => Path.GetFileNameWithoutExtension(path) ?? "";

        /// <summary>The name says "for disclosure" and not "internal review" (an original may itself be called 〇〇開示用).</summary>
        public static bool HasDisclosureName(string path) => Stem(path).Contains(DisclosureMark) && !Stem(path).Contains(ReviewMark);

        /// <summary>The name is the one a review PDF gets (and not a disclosure PDF made from such a file).</summary>
        public static bool HasReviewName(string path) => Stem(path).Contains(ReviewMark) && !Stem(path).Contains(DisclosureMark);

        /// <summary>True when a review PDF must not be saved here: a disclosure name, or an existing disclosure PDF.</summary>
        public static bool IsDisclosureTarget(string path) => HasDisclosureName(path) || OutputVerifier.IsFinalOutput(path);
    }
}
