using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Kuronuri.Core.Text
{
    /// <summary>
    /// Folds kanji variants (異体字) to one representative for search (ARCHITECTURE §11.5): 髙→高, 﨑→崎, 邊・邉→辺 and so on.
    /// Applied after NFKC. Every replacement is one code point to one code point, so the position map of
    /// <see cref="TextSearch.BuildIndex"/> stays valid. Variation selectors are always dropped, and radicals always replaced.
    /// </summary>
    public static class VariantFold
    {
        /// <summary>
        /// Each entry is the representative followed by its variants. Limited to variant forms seen in personal and place
        /// names. Different characters are NOT merged even when people confuse them: 斎 / 斉 (separate groups), 崎 / 埼.
        /// </summary>
        private static readonly string[] Groups =
        {
            "高髙", "崎﨑嵜", "辺邊邉", "斎齋斋", "斉齊齐", "浜濱濵", "沢澤", "広廣", "国國", "恵惠",
            "真眞", "槙槇", "曽曾", "富冨", "島嶋嶌", "徳德", "吉𠮷", "土𡈽", "桜櫻", "竜龍",
            "実實", "栄榮", "蔵藏", "条條", "寿壽", "滝瀧", "渕淵", "桧檜", "野埜", "峰峯",
            "柳栁", "関關", "黒黑", "円圓", "万萬", "与與", "礼禮", "鉄鐵", "県縣", "区區",
            "来來", "学學", "恒恆", "亀龜", "弥彌", "芦蘆", "剣劍劔", "館舘", "内內", "晋晉",
            "渋澁澀", "穂穗", "薮藪", "桑桒", "鴎鷗", "暁曉", "聡聰", "顕顯", "鶴靍靏", "増增",
            "沖冲", "涼凉", "衛衞", "村邨", "岳嶽", "峡峽", "彦彥", "伝傳", "戸戶", "教敎",
            "清淸", "青靑", "歩步", "郎郞", "猪豬", "緑綠", "寛寬", "巌巖", "園薗", "橋槗",
            "栃杤", "凛凜", "昇曻", "晃晄", "群羣", "瀬瀨", "頼賴", "懐懷",
        };

        /// <summary>
        /// CJK radicals and the kanji they look like. Some PDF writers record these codes for ordinary kanji of the text
        /// (⻑野, ⻄村), and NFKC, which replaces the Kangxi radicals (⾼ → 高), leaves this block alone. Not variants but the
        /// same character on the page, so they are replaced always, as NFKC is. Only radicals that are a whole kanji in the
        /// form used in Japan.
        /// </summary>
        private static readonly string[] Radicals =
        {
            "⺠民", "⻁虎", "⻄西", "⻆角", "⻑長", "⻘青", "⻝食", "⻣骨", "⻤鬼", "⻨麦", "⻩黄", "⻫斉", "⻭歯", "⻯竜", "⻲亀",
        };

        /// <summary>The pairs as written (radical, kanji), for tests.</summary>
        public static IReadOnlyList<string> RadicalList => Radicals;

        private static readonly Dictionary<int, int> RadicalMap = Radicals.ToDictionary(p => (int)p[0], p => (int)p[1]);

        private static readonly Dictionary<int, int> Map = Build();

        /// <summary>Variant code point → representative code point.</summary>
        public static IReadOnlyDictionary<int, int> Table => Map;

        /// <summary>The groups as written (representative first), for tests.</summary>
        public static IReadOnlyList<string> GroupList => Groups;

        private static Dictionary<int, int> Build()
        {
            var map = new Dictionary<int, int>();
            foreach (var g in Groups)
            {
                var cps = CodePoints(g);
                for (int i = 1; i < cps.Count; i++) map.Add(cps[i], cps[0]);   // Add throws on a duplicate: caught by the tests
            }
            return map;
        }

        public static List<int> CodePoints(string s)
        {
            var list = new List<int>(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { list.Add(char.ConvertToUtf32(s[i], s[i + 1])); i++; }
                else list.Add(s[i]);
            }
            return list;
        }

        /// <summary>Variation selectors (VS1–16 and the ideographic VS17–256). NFKC keeps them, so they must be removed for matching.</summary>
        public static bool IsVariationSelector(int cp) => (cp >= 0xFE00 && cp <= 0xFE0F) || (cp >= 0xE0100 && cp <= 0xE01EF);

        /// <summary>Drops variation selectors, replaces radicals by their kanji and, when <paramref name="variants"/> is true, replaces each variant by its representative.
        /// Lone surrogates are kept as they are.</summary>
        public static string Fold(string? s, bool variants)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder? sb = null;
            for (int i = 0; i < s!.Length;)
            {
                int cp, len;
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { cp = char.ConvertToUtf32(s[i], s[i + 1]); len = 2; }
                else { cp = s[i]; len = 1; }

                bool drop = IsVariationSelector(cp);
                int rep = RadicalMap.TryGetValue(cp, out int whole) ? whole : cp;
                if (!drop && variants && Map.TryGetValue(rep, out int r)) rep = r;
                if (sb == null && (drop || rep != cp)) sb = new StringBuilder(s.Length).Append(s, 0, i);
                if (sb != null && !drop)
                {
                    if (rep != cp) sb.Append(char.ConvertFromUtf32(rep));
                    else sb.Append(s, i, len);
                }
                i += len;
            }
            return sb == null ? s : sb.ToString();
        }
    }
}
