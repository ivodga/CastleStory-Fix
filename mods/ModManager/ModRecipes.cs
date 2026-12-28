// Castle Story Fix - Mod Manager: shared building recipes written in plain text in a setting.
//
// A recipe setting holds "10 planks, 2 cogs, 1 iron ingot". The value is stored in English (canonical names), the
// reader also accepts the French names ("10 planches, 2 engrenages, 1 lingot de fer", older configs), and the text
// shown to the player follows the game language. One catalog for every mod: Siege Plus, ProgressionRework, Fires…
// See MODDING.md, "Recipes".
using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using Brix.Game.AI;

namespace CastleStoryFix
{
    /// <summary>Building recipes written in plain text in a setting ("10 planks, 2 cogs"), shared by all mods.</summary>
    public static class ModRecipes
    {
        /// <summary>One resource a recipe can ask for.</summary>
        public sealed class Ingredient
        {
            /// <summary>English plural: the name written in the settings file ("iron ingots").</summary>
            public readonly string Key;
            public readonly string EnglishOne, French, FrenchOne;
            /// <summary>Game resource type (Brix.Game.AI).</summary>
            public readonly Type Type;

            internal Ingredient(string key, string one, string fr, string frOne, Type type)
            {
                Key = key; EnglishOne = one; French = fr; FrenchOne = frOne; Type = type;
            }

            /// <summary>Name in the game language, plural or singular.</summary>
            public string Name(int count) { return Name(count, ModLang.French); }
            public string Name(int count, bool french) { return french ? (count == 1 ? FrenchOne : French) : (count == 1 ? EnglishOne : Key); }
        }

        // "stones" = rubble (loose stone, Stones); "sulfur" = orange crystal
        static readonly Ingredient[] all =
        {
            new Ingredient("logs", "log", "bûches", "bûche", typeof(WoodBlock)),
            new Ingredient("planks", "plank", "planches", "planche", typeof(PlankBlock)),
            new Ingredient("sticks", "stick", "bâtons", "bâton", typeof(Stick)),
            new Ingredient("stones", "stone", "pierres", "pierre", typeof(Stones)),
            new Ingredient("stone bricks", "stone brick", "briques de pierre", "brique de pierre", typeof(StoneBlock)),
            new Ingredient("clay", "clay", "argile", "argile", typeof(Clay)),
            new Ingredient("terracotta", "terracotta", "terre cuite", "terre cuite", typeof(Terracotta)),
            new Ingredient("glass", "glass", "verre", "verre", typeof(Glass)),
            new Ingredient("iron ingots", "iron ingot", "lingots de fer", "lingot de fer", typeof(Iron)),
            new Ingredient("cogs", "cog", "engrenages", "engrenage", typeof(Cog)),
            new Ingredient("springs", "spring", "ressorts", "ressort", typeof(Spring)),
            new Ingredient("ropes", "rope", "cordes", "corde", typeof(Rope)),
            new Ingredient("fabrics", "fabric", "tissus", "tissu", typeof(Fabric)),
            new Ingredient("sulfur", "sulfur", "soufre", "soufre", typeof(OrangeCrystal)),
        };

        /// <summary>The catalog (a copy).</summary>
        public static Ingredient[] All { get { return (Ingredient[])all.Clone(); } }

        /// <summary>Default largest amount of one ingredient.</summary>
        public const int DefaultMax = 99;

        /// <summary>Tag for the ConfigDescription: the Mod Manager shows the setting with its recipe editor.</summary>
        public static string Tag(int max)
        {
            var names = new string[all.Length];
            for (int i = 0; i < all.Length; i++) names[i] = all[i].Key;
            return "recipe:" + string.Join("|", names) + "|max=" + max;
        }

        internal static string Norm(string s)
        {
            s = (s ?? "").Trim().ToLowerInvariant().Replace('’', '\'');
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s;
        }

        /// <summary>Ingredient from its name, English or French, plural or singular, any case; null if unknown.</summary>
        public static Ingredient Find(string name)
        {
            string n = Norm(name);
            if (n.Length == 0) return null;
            foreach (Ingredient i in all)
                if (n == i.Key || n == i.EnglishOne || n == Norm(i.French) || n == Norm(i.FrenchOne)) return i;
            return null;
        }

        /// <summary>Ingredient of a game resource type; null if not in the catalog.</summary>
        public static Ingredient Of(Type type)
        {
            foreach (Ingredient i in all) if (i.Type == type) return i;
            return null;
        }

        /// <summary>"10 planks, 2 cogs" (or French) → amounts in the written order, each clamped to max; the same
        /// ingredient twice is added up. Unreadable terms are skipped and given back in <paramref name="rejected"/>.</summary>
        public static List<KeyValuePair<Ingredient, int>> Parse(string text, int max, List<string> rejected)
        {
            var list = new List<KeyValuePair<Ingredient, int>>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (string part in text.Split(',', ';'))
            {
                string p = part.Trim();
                if (p.Length == 0) continue;
                int sp = p.IndexOf(' '), n = 0;
                Ingredient ing = null;
                if (sp > 0 && int.TryParse(p.Substring(0, sp), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) ing = Find(p.Substring(sp + 1));
                if (ing == null || n < 0) { if (rejected != null) rejected.Add(p); continue; }
                if (n > max) n = max;
                int at = list.FindIndex(kv => kv.Key == ing);
                if (at >= 0) list[at] = new KeyValuePair<Ingredient, int>(ing, Math.Min(max, list[at].Value + n));
                else if (n > 0) list.Add(new KeyValuePair<Ingredient, int>(ing, n));
            }
            return list;
        }

        /// <summary>Same, as game types and amounts.</summary>
        public static KeyValuePair<Type, int>[] ParseTypes(string text, int max, List<string> rejected)
        {
            List<KeyValuePair<Ingredient, int>> list = Parse(text, max, rejected);
            var r = new KeyValuePair<Type, int>[list.Count];
            for (int i = 0; i < list.Count; i++) r[i] = new KeyValuePair<Type, int>(list[i].Key.Type, list[i].Value);
            return r;
        }

        /// <summary>"10 planks, 1 cog" in English (french false) or French.</summary>
        public static string Format(List<KeyValuePair<Ingredient, int>> list, bool french)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<Ingredient, int> kv in list) parts.Add(kv.Value + " " + kv.Key.Name(kv.Value, french));
            return string.Join(", ", parts.ToArray());
        }

        /// <summary>The recipe as understood, in the game language; empty or unreadable: <paramref name="fallback"/>
        /// (read the same way).</summary>
        public static string Display(string text, string fallback, int max)
        {
            List<KeyValuePair<Ingredient, int>> list = Parse(text, max, null);
            if (list.Count == 0 && fallback != null) list = Parse(fallback, max, null);
            return Format(list, ModLang.French);
        }

        /// <summary>The recipe written with the English names (what the settings file keeps). Null if a term is
        /// unreadable (the text is then left as the player wrote it).</summary>
        public static string ToEnglish(string text, int max)
        {
            var rejected = new List<string>();
            List<KeyValuePair<Ingredient, int>> list = Parse(text, max, rejected);
            return rejected.Count > 0 ? null : Format(list, false);
        }

        /// <summary>Binds a recipe setting (English default, recipe editor tag). A value still written with the
        /// French names is rewritten once in English, same amounts.</summary>
        public static ConfigEntry<string> Bind(ConfigFile cfg, string section, string key, string defaultText, string description, int order, int max)
        {
            ConfigEntry<string> e = cfg.Bind(section, key, ToEnglish(defaultText, max) ?? defaultText,
                new ConfigDescription(description, null, order, Tag(max)));
            ToEnglish(e, max);
            return e;
        }

        /// <summary>Rewrites the setting with the English names if it reads fully and differs; true if changed.</summary>
        public static bool ToEnglish(ConfigEntry<string> e, int max)
        {
            if (e == null || string.IsNullOrEmpty(e.Value)) return false;
            string en = ToEnglish(e.Value, max);
            if (en == null || en.Length == 0 || en == e.Value) return false;
            e.Value = en;
            return true;
        }
    }
}
