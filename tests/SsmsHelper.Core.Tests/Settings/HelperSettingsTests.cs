using SsmsHelper.Core.Settings;

namespace SsmsHelper.Core.Tests.Settings;

public class HelperSettingsTests
{
    [Fact]
    public void Defaults_KeepAutomaticSourceEditsOff_AndThirtyMinuteCache()
    {
        var settings = HelperSettings.Default;
        Assert.True(settings.CompletionList);
        Assert.False(settings.AutoTableAliases);
        Assert.False(settings.AutoTableHints);
        Assert.Equal("NOLOCK", settings.DefaultTableHints);
        Assert.False(settings.AutoInsertJoinConditions);
        Assert.True(settings.CopyAsInsert);
        Assert.True(settings.CloseQuotes);
        Assert.True(settings.ClauseKeywords);
        Assert.True(settings.Snippets);
        Assert.True(settings.JoinAutoOpen);
        Assert.True(settings.InsertHelper);
        Assert.True(settings.StarExpansion);
        Assert.True(settings.ExecHelper);
        Assert.True(settings.ScriptObject);
        Assert.True(settings.WhereSafetyCheck);
        Assert.True(settings.RefreshWithIntelliSense);
        Assert.True(settings.ReloadAfterDdl);
        Assert.Equal(30, settings.SchemaCacheMinutes);
    }

    [Fact]
    public void EmptyStore_GivesDefaults()
    {
        Assert.Equal(HelperSettings.Default, HelperSettings.FromValues(_ => null));
    }

    [Fact]
    public void RoundTrips()
    {
        var settings = new HelperSettings { CompletionList = false, AutoTableAliases = true, AutoInsertJoinConditions = true, AutoTableHints = true, DefaultTableHints = "NOLOCK, NOWAIT", Snippets = false, ExecHelper = false, ScriptObject = false, CopyAsInsert = false, ClauseKeywords = false, CloseQuotes = false, WhereSafetyCheck = false, RefreshWithIntelliSense = false, ReloadAfterDdl = false, SchemaCacheMinutes = 90 };
        var values = settings.ToValues();
        Assert.Equal(settings, HelperSettings.FromValues(name => values.TryGetValue(name, out var v) ? v : null));
    }

    [Fact]
    public void UnreadableValues_FallBackToDefaults()
    {
        var settings = HelperSettings.FromValues(name => name switch
        {
            nameof(HelperSettings.Snippets) => "maybe",
            nameof(HelperSettings.AutoTableHints) => "x",
            nameof(HelperSettings.SchemaCacheMinutes) => "x",
            _ => null,
        });
        Assert.Equal(HelperSettings.Default, settings);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("  ", "")]
    [InlineData("noloCK ,nowait ", "NOLOCK, NOWAIT")]
    [InlineData("unknown", "")]
    [InlineData("NOLOCK, HOLDLOCK", "")]
    public void StoredHintsAreNormalizedAndInvalidValuesAreSuppressed(string stored, string expected)
    {
        var settings = HelperSettings.FromValues(name => name == nameof(HelperSettings.DefaultTableHints) ? stored : null);
        Assert.Equal(expected, settings.DefaultTableHints);
        Assert.Equal(expected, settings.ToValues()[nameof(HelperSettings.DefaultTableHints)]);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    [InlineData("noLock, nowait", "NOLOCK, NOWAIT")]
    [InlineData("updlock, rowlock, readpast", "UPDLOCK, ROWLOCK, READPAST")]
    [InlineData("forceSeek", "FORCESEEK")]
    [InlineData("nolock,", null)]
    [InlineData(", NOLOCK", null)]
    [InlineData("NOLOCK,,NOWAIT", null)]
    [InlineData("NOLOCK NOWAIT", null)]
    [InlineData("WITH (NOLOCK)", null)]
    [InlineData("NOLOCK) -- comment", null)]
    [InlineData("NOLOCK, /* comment */ NOWAIT", null)]
    [InlineData("NOLOCK; SELECT 1", null)]
    [InlineData("NOLOCK, nolock", null)]
    [InlineData("INDEX (IX_A)", null)]
    [InlineData("FORCESEEK (IX_A (Id))", null)]
    [InlineData("ROWLOCK, PAGLOCK", null)]
    [InlineData("NOLOCK, ROWLOCK", null)]
    [InlineData("READUNCOMMITTED, READCOMMITTED", null)]
    [InlineData("HOLDLOCK, SERIALIZABLE", null)]
    [InlineData("NOLOCK, UPDLOCK", null)]
    [InlineData("NOLOCK, XLOCK", null)]
    [InlineData("FORCESEEK, FORCESCAN", null)]
    [InlineData("TABLOCK, NOWAIT", null)]
    [InlineData("TABLOCKX, NOWAIT", null)]
    public void ValidatesHintKeywordsAndConflicts(string? value, string? expected)
    {
        Assert.Equal(expected is not null, TableHints.TryNormalize(value, out var actual));
        Assert.Equal(expected ?? string.Empty, actual);
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("-5", 1)]
    [InlineData("1", 1)]
    [InlineData("1440", 1440)]
    [InlineData("100000", 1440)]
    public void SchemaCacheMinutes_IsKeptInRange(string stored, int expected)
    {
        var settings = HelperSettings.FromValues(name => name == nameof(HelperSettings.SchemaCacheMinutes) ? stored : null);
        Assert.Equal(expected, settings.SchemaCacheMinutes);
        Assert.Equal(expected, (new HelperSettings { SchemaCacheMinutes = int.Parse(stored) }).Normalized().SchemaCacheMinutes);
    }
}
