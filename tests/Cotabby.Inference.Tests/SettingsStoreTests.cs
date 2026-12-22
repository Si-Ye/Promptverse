using System.IO;
using System.Globalization;
using System.Text.Json;
using Cotabby.App.Settings;
using Cotabby.Core.Input;

namespace Cotabby.Inference.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"cotabby-settings-{Guid.NewGuid():N}");
    private readonly SettingsStore _store;

    public SettingsStoreTests() => _store = SettingsStore.InDirectory(_directory);

    [Fact]
    public void AlignmentDefaultsToAutomaticWithoutChangingExistingAppearance()
    {
        var settings = SettingsStore.Parse("""
            {"GhostFontFamily":"Consolas","GhostTextSizeMultiplier":1.3,"GhostTextOpacity":0.6,"ShowAcceptanceHint":false}
            """);
        Assert.Equal(default, settings.AlignmentFor("Notepad"));
        Assert.Empty(settings.AppAlignments);
        Assert.Equal("Consolas", settings.GhostFontFamily);
        Assert.Equal(1.3, settings.GhostTextSizeMultiplier);
        Assert.Equal(0.6, settings.GhostTextOpacity);
        Assert.False(settings.ShowAcceptanceHint);
    }

    [Fact]
    public void PerAppAutomaticIsDistinctFromFollowingTheGlobalAdjustment()
    {
        var global = new GhostAlignment(1.5, -2, 1);
        var settings = new AppSettings { InlineAlignment = global };
        settings.AppAlignments["notepad"] = default;
        settings.AppAlignments["Code"] = new(-1, 0.5, -0.5);
        _store.Save(settings);
        var loaded = _store.Load();
        Assert.Equal(default, loaded.AlignmentFor("Notepad"));
        Assert.Equal(new GhostAlignment(-1, 0.5, -0.5), loaded.AlignmentFor("CODE"));
        Assert.Equal(global, loaded.AlignmentFor("code-insiders"));
        Assert.Equal(global, loaded.AlignmentFor(null));
        Assert.True(loaded.AppAlignments.Remove("NOTEPAD"));
        Assert.Equal(global, loaded.AlignmentFor("Notepad"));
    }

    [Fact]
    public void InvalidAppKeysAndExtremeOffsetsAreSanitizedIndependently()
    {
        var settings = SettingsStore.Parse("""
            {"Enabled":false,"InlineAlignment":{"X":-500,"Y":1000,"Size":50},
             "AppAlignments":{"  notepad.EXE ":{"Y":1},"NOTEPAD":{"X":2},"a/b":{},".exe":{}," ":{},"*":{}}}
            """);
        Assert.False(settings.Enabled);
        Assert.Equal(new GhostAlignment(-12, 12, 6), settings.InlineAlignment);
        Assert.Single(settings.AppAlignments);
        Assert.Equal(new GhostAlignment(2, 0, 0), settings.AlignmentFor("notepad"));
        Assert.Empty(SettingsStore.Parse("""{"AppAlignments":null}""").AppAlignments);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("，我打算去公园", 2)]
    [InlineData("，明天再去", 3)]
    public void WindowsWordBreakerRecognizesTheWordFollowingAChineseComma(string text, int expectedEnd) =>
        Assert.Equal(expectedEnd, Win32.Text.IcuWordBreaker.FirstWordEnd(text, 1, text.Length));

    [Theory]
    [InlineData("very_short", 4)]
    [InlineData("short", 7)]
    [InlineData("medium", 12)]
    [InlineData("long", 20)]
    public void LegacyRangeAndPresentationOptionsSurvive(string preset, int upper)
    {
        var settings = SettingsStore.Parse($$"""
            { "CompletionLengthPreset": "{{preset}}", "AllowMultiLine": true, "StreamWhileGenerating": false,
              "DebounceMs": 120, "AcceptPunctuationWithWord": false, "ShowFollowingWords": false }
            """).ToSuggestionSettings();
        Assert.Equal(upper, settings.WordRange.HighWords);
        Assert.True(settings.AllowMultiLine);
        Assert.False(settings.StreamWhileGenerating);
        Assert.Equal(120, settings.DebounceMs);
        Assert.False(settings.AcceptPunctuationWithWord);
        Assert.False(settings.ShowFollowingWords);
    }

    [Fact]
    public void LegacyCustomRangeDoesNotTurnIntoAPreset()
    {
        var settings = SettingsStore.Parse("""
            { "UseCustomWordRange": true, "CustomLowWords": 6, "CustomHighWords": 16, "StreamWhileGenerating": true }
            """).ToSuggestionSettings();
        Assert.Equal(6, settings.WordRange.LowWords);
        Assert.Equal(16, settings.WordRange.HighWords);
        Assert.True(settings.StreamWhileGenerating);
    }

    [Theory]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-SG", "zh-Hans")]
    [InlineData("zh-Hans", "zh-Hans")]
    [InlineData("zh-TW", "en")]
    [InlineData("en-US", "en")]
    [InlineData("ja-JP", "en")]
    public void LegacySettings_FollowTheSystemDisplayLanguage(string systemCulture, string expected)
    {
        File.WriteAllText(_store.Path, """{"Languages":["English"]}""");

        var settings = _store.Load();

        Assert.Equal(InterfaceLanguage.System, settings.InterfaceLanguage);
        Assert.Equal(expected, UiCulture.Resolve(settings.InterfaceLanguage, CultureInfo.GetCultureInfo(systemCulture)).Name);
    }

    [Theory]
    [InlineData(InterfaceLanguage.SimplifiedChinese, "en-US", "zh-Hans", "English")]
    [InlineData(InterfaceLanguage.English, "zh-CN", "en", "Simplified Chinese")]
    public void InterfaceLanguage_ReloadsIndependentlyOfWritingLanguages(
        InterfaceLanguage choice, string systemCulture, string expected, string writingLanguage)
    {
        _store.Save(new AppSettings { InterfaceLanguage = choice, Languages = [writingLanguage] });

        var restarted = SettingsStore.InDirectory(_directory).Load();

        Assert.Equal(choice, restarted.InterfaceLanguage);
        Assert.Equal(expected, UiCulture.Resolve(restarted.InterfaceLanguage, CultureInfo.GetCultureInfo(systemCulture)).Name);
        Assert.Equal(new[] { writingLanguage }, restarted.Languages);
        Assert.Equal(new[] { writingLanguage }, restarted.ToSuggestionSettings().Languages);
    }

    [Theory]
    [InlineData("99")]
    [InlineData("\"FutureLanguage\"")]
    [InlineData("null")]
    public void UnknownInterfaceLanguage_FallsBackWithoutLosingOtherPreferences(string value)
    {
        File.WriteAllText(_store.Path, $$"""{"InterfaceLanguage":{{value}},"Enabled":false}""");

        var settings = _store.Load();

        Assert.Equal(InterfaceLanguage.System, settings.InterfaceLanguage);
        Assert.False(settings.Enabled);
    }

    [Theory]
    [InlineData("""{"Enabled":false}""", "")]
    [InlineData("""{"GhostFontFamily":null}""", "")]
    [InlineData("""{"GhostFontFamily":"Consolas"}""", "Consolas")]
    public void GhostFont_UsesAutomaticForLegacySettingsAndReloadsExplicitFamily(string json, string expected)
    {
        File.WriteAllText(_store.Path, json);
        _store.Save(_store.Load());

        Assert.Equal(expected, SettingsStore.InDirectory(_directory).Load().GhostFontFamily);
    }

    [Fact]
    public void CorruptFile_IsBackedUpBeforeTheDefaultsLoad()
    {
        File.WriteAllText(_store.Path, "{ \"Enabled\": fal");

        var settings = _store.Load();

        Assert.True(settings.Enabled);
        var backup = Assert.Single(Directory.GetFiles(_directory, "settings.json.corrupt-*"));
        Assert.Equal("{ \"Enabled\": fal", File.ReadAllText(backup));
    }

    [Fact]
    public void FileThatIsNotAnObject_IsBackedUp()
    {
        File.WriteAllText(_store.Path, "[1, 2]");

        _store.Load();

        Assert.Single(Directory.GetFiles(_directory, "settings.json.corrupt-*"));
    }

    [Fact]
    public void FileThatCannotBeRead_IsNotTreatedAsCorruptAndIsNeverSavedOver()
    {
        _store.Save(new AppSettings { Enabled = false, UserName = "Ada" });
        var saved = File.ReadAllText(_store.Path);

        AppSettings settings;
        using (new FileStream(_store.Path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            settings = _store.Load();
        }

        Assert.True(settings.Enabled);
        Assert.True(_store.CouldNotRead);
        Assert.Empty(Directory.GetFiles(_directory, "settings.json.corrupt-*"));
        _store.Save(new AppSettings());
        Assert.Equal(saved, File.ReadAllText(_store.Path));
    }

    [Fact]
    public async Task FileHeldForAMoment_IsReadOnceItIsFree()
    {
        _store.Save(new AppSettings { UserName = "Ada" });

        var held = new FileStream(_store.Path, FileMode.Open, FileAccess.Read, FileShare.None);
        var release = Task.Delay(300).ContinueWith(_ => held.Dispose());
        var settings = _store.Load();
        await release;

        Assert.Equal("Ada", settings.UserName);
        Assert.False(_store.CouldNotRead);
    }

    [Fact]
    public void CorruptFile_CanBeSavedOver()
    {
        File.WriteAllText(_store.Path, "not json");

        _store.Load();
        _store.Save(new AppSettings { UserName = "Ada" });

        Assert.False(_store.CouldNotRead);
        Assert.Equal("Ada", _store.Load().UserName);
    }

    [Fact]
    public void NullLists_BecomeEmptyOrDefault()
    {
        var settings = SettingsStore.Parse("""
            {
              "TypingHistoryExcludedApps": null,
              "BlockedApps": null,
              "ShortcutOverrides": null,
              "Languages": null,
              "UserName": null,
              "Enabled": false
            }
            """);

        Assert.Empty(settings.TypingHistoryExcludedApps);
        Assert.Empty(settings.BlockedApps);
        Assert.Empty(settings.ShortcutOverrides);
        Assert.NotEmpty(settings.Languages);
        Assert.Equal("", settings.UserName);
        Assert.False(settings.Enabled);
        // The settings that read the lists must not throw.
        _ = settings.ToSuggestionSettings();
        _ = settings.TypingHistoryPreferences;
    }

    [Fact]
    public void NullEntries_AreDroppedFromNameLists()
    {
        var settings = SettingsStore.Parse("""{ "BlockedApps": ["notepad", null] }""");

        Assert.Equal(["notepad"], settings.BlockedApps);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void LegacyAcceptKeyOfAnotherType_KeepsTheDefault(string value)
    {
        var settings = SettingsStore.Parse($$"""{ "AcceptSuggestionKey": {{value}}, "Enabled": false }""");

        Assert.Equal(KeyBinding.Backtick, settings.AcceptAll);
        Assert.False(settings.Enabled);
    }

    [Fact]
    public void LegacyAcceptKeyName_IsStillMigrated()
    {
        var settings = SettingsStore.Parse("""{ "AcceptSuggestionKey": "tilde" }""");

        Assert.Equal(KeyBinding.VkBacktick, settings.AcceptAll.VirtualKey);
        Assert.Equal(KeyModifiers.Shift, settings.AcceptAll.Modifiers);
    }

    [Fact]
    public void Save_RoundTripsAndLeavesNoTemporaryFile()
    {
        var settings = new AppSettings { UserName = "Ada", BlockedApps = ["slack"] };

        _store.Save(settings);
        var loaded = _store.Load();

        Assert.Equal("Ada", loaded.UserName);
        Assert.Equal(["slack"], loaded.BlockedApps);
        Assert.False(File.Exists(_store.Path + ".tmp"));
        Assert.Empty(Directory.GetFiles(_directory, "settings.json.corrupt-*"));
        Assert.NotNull(JsonDocument.Parse(File.ReadAllText(_store.Path)));
    }
}
