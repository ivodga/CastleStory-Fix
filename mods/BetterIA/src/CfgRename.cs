using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;

// Renamed or removed options: the value set under the old name is carried over once, then the old name disappears from the file.

namespace CastleStoryFix
{
	internal static class CfgRename
	{
		private static readonly PropertyInfo orphans = typeof(ConfigFile).GetProperty("OrphanedEntries", BindingFlags.Instance | BindingFlags.NonPublic);

		private static Dictionary<ConfigDefinition, string> Orphans(ConfigFile cfg)
		{
			if (orphans == null)
			{
				return null;
			}
			return orphans.GetValue(cfg, null) as Dictionary<ConfigDefinition, string>;
		}

		public static void From(ConfigFile cfg, string section, string oldKey, ConfigEntryBase entry)
		{
			try
			{
				Dictionary<ConfigDefinition, string> dictionary = Orphans(cfg);
				ConfigDefinition key = new ConfigDefinition(section, oldKey);
				if (dictionary != null && dictionary.TryGetValue(key, out var value))
				{
					entry.SetSerializedValue(value);
					dictionary.Remove(key);
					cfg.Save();
				}
			}
			catch
			{
			}
		}

		// Renamed setting (section and/or key): carries the old value into the setting already declared under the new name.
		public static void Move(ConfigFile cfg, string oldSection, string oldKey, string newSection, string newKey)
		{
			try
			{
				ConfigDefinition def = new ConfigDefinition(newSection, newKey);
				if (cfg.ContainsKey(def))
				{
					From(cfg, oldSection, oldKey, cfg[def]);
				}
			}
			catch
			{
			}
		}

		public static void Drop(ConfigFile cfg, string section, params string[] keys)
		{
			try
			{
				Dictionary<ConfigDefinition, string> dictionary = Orphans(cfg);
				if (dictionary == null)
				{
					return;
				}
				bool flag = false;
				foreach (string key in keys)
				{
					try
					{
						flag |= dictionary.Remove(new ConfigDefinition(section, key));
					}
					catch
					{
					}
				}
				if (flag)
				{
					cfg.Save();
				}
			}
			catch
			{
			}
		}

		// Renamed section: the values of the old section are carried over by the settings of the same name in the
		// new one (once), then the old lines are removed from the file.
		public static void Section(ConfigFile cfg, string oldSection, string newSection)
		{
			try
			{
				Dictionary<ConfigDefinition, string> dictionary = Orphans(cfg);
				if (dictionary == null)
				{
					return;
				}
				bool flag = false;
				foreach (ConfigDefinition key in new List<ConfigDefinition>(dictionary.Keys))
				{
					if (key.Section != oldSection)
					{
						continue;
					}
					ConfigDefinition def = new ConfigDefinition(newSection, key.Key);
					if (cfg.ContainsKey(def))
					{
						try
						{
							cfg[def].SetSerializedValue(dictionary[key]);
						}
						catch
						{
						}
						dictionary.Remove(key);
						flag = true;
					}
				}
				if (flag)
				{
					cfg.Save();
				}
			}
			catch
			{
			}
		}
	}
}
