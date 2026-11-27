using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using YamlDotNet.Serialization;

// Adapted from AzumattDev/LocalizationManager, MIT-0.
namespace LocalizationManager;

public class Localizer
{
    private static readonly AccessTools.FieldRef<Localization, Dictionary<string, string>> Translations =
        AccessTools.FieldRefAccess<Localization, Dictionary<string, string>>("m_translations");
    private static readonly Action<Localization, string, string> AddWord =
        AccessTools.MethodDelegate<Action<Localization, string, string>>(AccessTools.DeclaredMethod(
            typeof(Localization), "AddWord", new[] { typeof(string), typeof(string) }));
    private static readonly Dictionary<string, Dictionary<string, Func<string>>> PlaceholderProcessors = new();
    private static readonly List<Action> UnsubscribePlaceholderSettings = [];
    private static readonly Dictionary<string, Dictionary<string, string>> LoadedTexts = new();
    private static ConditionalWeakTable<Localization, LanguageState> LocalizationLanguages = new();
    private static readonly List<WeakReference<Localization>> LocalizationObjects = [];
    private static readonly List<string> FileExtensions = [".json", ".yml"];
    private static readonly IDeserializer Yaml = new DeserializerBuilder().IgnoreFields().WithDuplicateKeyChecking().Build();
    private static readonly Lazy<Dictionary<string, string>> English = new(() =>
        ReadBuiltIn("English") ?? throw new InvalidDataException("Groundwork's embedded English translations are missing."));
    private static BaseUnityPlugin? _plugin;
    private static Harmony? _harmony;
    private static bool _patched;

    public static event Action? OnLocalizationComplete;

    internal static string EnglishText(string key) => English.Value[key];

    internal static string DisplayText(string key)
    {
        // Config tags can be inspected before Valheim has initialized the player's language.
        if (LoadedTexts.Count != 0 && (FejdStartup.instance || Game.instance) &&
            LocalizationLanguages.TryGetValue(Localization.instance, out LanguageState state) &&
            LoadedTexts[state.Language].TryGetValue(key, out string text))
        {
            return text;
        }
        return EnglishText(key);
    }

    private static BaseUnityPlugin Plugin
    {
        get
        {
            if (_plugin is not null)
            {
                return _plugin;
            }

            IEnumerable<TypeInfo> types;
            try
            {
                types = Assembly.GetExecutingAssembly().DefinedTypes.ToList();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t != null).Select(t => t!.GetTypeInfo());
            }

            TypeInfo pluginType = types.First(t => t.IsClass && typeof(BaseUnityPlugin).IsAssignableFrom(t));
            _plugin = (BaseUnityPlugin)Chainloader.ManagerObject.GetComponent(pluginType);
            return _plugin;
        }
    }

    public static void Load()
    {
        BaseUnityPlugin plugin = Plugin;
        if (_patched)
        {
            return;
        }

        Harmony harmony = new($"{plugin.Info.Metadata.GUID}.LocalizationManager");
        try
        {
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(Localization), nameof(Localization.SetupLanguage)),
                postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(Localizer), nameof(LoadLocalization))));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(FejdStartup), "SetupGui"),
                postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(Localizer), nameof(LoadLocalizationLater))));
            harmony.Patch(
                AccessTools.DeclaredMethod(typeof(FejdStartup), "Start"),
                postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(Localizer), nameof(SafeCallLocalizeComplete))));
            _harmony = harmony;
            _patched = true;
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    public static void Unload()
    {
        try
        {
            if (_patched)
            {
                _harmony?.UnpatchSelf();
            }
        }
        finally
        {
            _patched = false;
            _harmony = null;
            foreach (Action unsubscribe in UnsubscribePlaceholderSettings)
            {
                unsubscribe();
            }
            UnsubscribePlaceholderSettings.Clear();
            PlaceholderProcessors.Clear();
            LoadedTexts.Clear();
            LocalizationLanguages = new ConditionalWeakTable<Localization, LanguageState>();
            LocalizationObjects.Clear();
            OnLocalizationComplete = null;
            _plugin = null;
        }
    }

    public static void AddPlaceholder<T>(
        string key,
        string placeholder,
        ConfigEntry<T> config,
        Func<T, string>? convertConfigValue = null) where T : notnull
    {
        convertConfigValue ??= value => value.ToString();
        if (!PlaceholderProcessors.ContainsKey(key))
        {
            PlaceholderProcessors[key] = new Dictionary<string, Func<string>>();
        }

        void UpdatePlaceholder()
        {
            PlaceholderProcessors[key][placeholder] = () => convertConfigValue(config.Value);
            if (Localization.instance != null)
            {
                UpdatePlaceholderText(Localization.instance, key);
            }
        }

        EventHandler onChanged = (_, _) => UpdatePlaceholder();
        config.SettingChanged += onChanged;
        UnsubscribePlaceholderSettings.Add(() => config.SettingChanged -= onChanged);
        if (Localization.instance != null && LoadedTexts.ContainsKey(Localization.instance.GetSelectedLanguage()))
        {
            UpdatePlaceholder();
        }
    }

    public static void AddText(string key, string text)
    {
        List<WeakReference<Localization>> remove = [];
        foreach (WeakReference<Localization> reference in LocalizationObjects)
        {
            if (!reference.TryGetTarget(out Localization localization))
            {
                remove.Add(reference);
                continue;
            }

            if (!LocalizationLanguages.TryGetValue(localization, out LanguageState state) ||
                !LoadedTexts.TryGetValue(state.Language, out Dictionary<string, string> texts) ||
                Translations(localization).ContainsKey(key))
            {
                continue;
            }

            texts[key] = text;
            AddWord(localization, key, text);
        }

        foreach (WeakReference<Localization> reference in remove)
        {
            LocalizationObjects.Remove(reference);
        }
    }

    public static void LoadLocalizationLater()
    {
        if (Localization.instance != null)
        {
            LoadLocalization(Localization.instance, Localization.instance.GetSelectedLanguage());
        }
    }

    public static void SafeCallLocalizeComplete()
    {
        OnLocalizationComplete?.Invoke();
    }

    private static void LoadLocalization(Localization __instance, string language)
    {
        if (!LocalizationLanguages.Remove(__instance))
        {
            LocalizationObjects.Add(new WeakReference<Localization>(__instance));
        }

        LocalizationLanguages.Add(__instance, new LanguageState(language));

        var localizationTexts = new Dictionary<string, string>(English.Value, StringComparer.Ordinal);
        var files = FindExternalLocalizationFiles(language);
        foreach (var file in files.Where(f => f.English))
        {
            MergeFile(localizationTexts, file.Path);
        }
        if (!string.Equals(language, "English", StringComparison.OrdinalIgnoreCase))
        {
            if (ReadBuiltIn(language) is { } builtIn)
            {
                foreach (var entry in builtIn) localizationTexts[entry.Key] = entry.Value;
            }
            foreach (var file in files.Where(f => !f.English))
            {
                MergeFile(localizationTexts, file.Path);
            }
        }

        LoadedTexts[language] = localizationTexts;
        foreach (string key in localizationTexts.Keys)
        {
            UpdatePlaceholderText(__instance, key);
        }
    }

    private static void MergeFile(Dictionary<string, string> texts, string path)
    {
        try
        {
            using var reader = File.OpenText(path);
            if (Yaml.Deserialize<Dictionary<string, string>>(reader) is { } layer)
            {
                foreach (var entry in layer)
                    if (entry.Value != null) texts[entry.Key] = entry.Value;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or YamlDotNet.Core.YamlException)
        {
            Debug.LogWarning($"Groundwork could not read translation file '{path}': {e.Message}");
        }
    }

    private static List<(string Path, bool English, int Priority)> FindExternalLocalizationFiles(string language)
    {
        var files = new List<(string Path, bool English, int Priority)>();
        string modName = Plugin.Info.Metadata.Name;
        string english = modName + ".English";
        string selected = modName + "." + language;
        string? dllDirectory = Path.GetDirectoryName(Plugin.Info.Location);
        string config = Paths.ConfigPath;
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var directories = new List<DirectoryInfo> { new(Paths.BepInExRootPath) };
        for (int i = 0; i < directories.Count; i++)
        {
            var directory = directories[i];
            try
            {
                string path = directory.FullName;
                bool packageParent = path.Equals(Paths.PluginPath, comparison) || path.Equals(config, comparison);
                int priority = path.Equals(config, comparison) || path.StartsWith(config + Path.DirectorySeparatorChar, comparison) ? 2 :
                    path.Equals(dllDirectory, comparison) ? 0 : 1;
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    if (entry is DirectoryInfo child)
                    {
                        // BepInEx profiles can link plugins, config and individual package folders.
                        if ((child.Attributes & FileAttributes.ReparsePoint) == 0 || packageParent ||
                            child.FullName.Equals(config, comparison) || child.FullName.Equals(Paths.PluginPath, comparison))
                            directories.Add(child);
                        continue;
                    }
                    if (!FileExtensions.Contains(entry.Extension, StringComparer.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileNameWithoutExtension(entry.Name);
                    bool isEnglish = name.Equals(english, StringComparison.OrdinalIgnoreCase);
                    if (isEnglish || name.Equals(selected, StringComparison.OrdinalIgnoreCase))
                        files.Add((entry.FullName, isEnglish, priority));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"Groundwork could not scan translation directory '{directory.FullName}': {e.Message}");
            }
        }
        return files.OrderBy(f => f.Priority).ThenBy(f => f.Path.Replace(Path.DirectorySeparatorChar, '/'), StringComparer.Ordinal).ToList();
    }

    private static void UpdatePlaceholderText(Localization localization, string key)
    {
        if (!LocalizationLanguages.TryGetValue(localization, out LanguageState state) ||
            !LoadedTexts.TryGetValue(state.Language, out Dictionary<string, string> texts) ||
            !texts.TryGetValue(key, out string text))
        {
            return;
        }

        if (PlaceholderProcessors.TryGetValue(key, out Dictionary<string, Func<string>> textProcessors))
        {
            text = textProcessors.Aggregate(text, (current, entry) => current.Replace("{" + entry.Key + "}", entry.Value()));
        }

        AddWord(localization, key, text);
    }

    private static Dictionary<string, string>? ReadBuiltIn(string language)
    {
        foreach (string extension in FileExtensions)
        {
            if (ReadEmbeddedFileBytes("translations." + language + extension) is { } data)
            {
                return Yaml.Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(data));
            }
        }

        return null;
    }

    public static byte[]? ReadEmbeddedFileBytes(string resourceFileName, Assembly? containingAssembly = null)
    {
        using MemoryStream stream = new();
        containingAssembly ??= Assembly.GetExecutingAssembly();
        if (containingAssembly.GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(resourceFileName, StringComparison.Ordinal)) is { } resourceName)
        {
            containingAssembly.GetManifestResourceStream(resourceName)?.CopyTo(stream);
        }

        return stream.Length == 0 ? null : stream.ToArray();
    }

    private sealed class LanguageState(string language)
    {
        internal readonly string Language = language;
    }
}

public static class LocalizationManagerVersion
{
    public const string Version = "1.4.0";
}
