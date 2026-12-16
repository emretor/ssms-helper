using System;
using System.Collections.Generic;
using System.Globalization;

namespace SsmsHelper.Core.Settings;

/// <summary>
/// User settings (Tools > Options > SSMS Helper). Stored as string values so the Vsix can keep them in the VS
/// settings store; missing or unreadable values fall back to the defaults, so an older or hand-edited store never
/// breaks a helper.
/// </summary>
public sealed record HelperSettings
{
    public const int DefaultSchemaCacheMinutes = 30;
    public const int MinSchemaCacheMinutes = 1;
    public const int MaxSchemaCacheMinutes = 24 * 60;
    public const string DefaultTableHintList = "NOLOCK";

    public static HelperSettings Default { get; } = new();

    /// <summary>Our completion list: tables after FROM, columns after SET / WHERE, keywords after SELECT *.</summary>
    public bool CompletionList { get; init; } = true;

    /// <summary>Append a unique alias when accepting a table or view in FROM or JOIN.</summary>
    public bool AutoTableAliases { get; init; }

    /// <summary>Append table hints to eligible table or view picks in SELECT queries.</summary>
    public bool AutoTableHints { get; init; }

    public string DefaultTableHints { get; init; } = DefaultTableHintList;

    /// <summary>Insert the sole foreign-key condition when a JOIN table is picked and gets an automatic alias.</summary>
    public bool AutoInsertJoinConditions { get; init; }

    /// <summary>Tab expands snippet shortcuts such as ssf.</summary>
    public bool Snippets { get; init; } = true;

    /// <summary>The JOIN list opens by itself after "JOIN table alias " and "ON ". The Suggest Join command always works.</summary>
    public bool JoinAutoOpen { get; init; } = true;

    /// <summary>Tab / Shift+Enter / IntelliSense pick after "INSERT INTO table".</summary>
    public bool InsertHelper { get; init; } = true;

    /// <summary>Tab / Shift+Enter right after the * in "SELECT * FROM".</summary>
    public bool StarExpansion { get; init; } = true;

    /// <summary>Tab / Shift+Enter / IntelliSense pick after "EXEC procedure".</summary>
    public bool ExecHelper { get; init; } = true;

    /// <summary>F12 scripts the object under the caret into a new query window.</summary>
    public bool ScriptObject { get; init; } = true;

    /// <summary>Results grid right-click: Copy as INSERT (with and without identity).</summary>
    public bool CopyAsInsert { get; init; } = true;

    /// <summary>Typing a word where a keyword comes next lists the keywords: gr gives GROUP BY (SSM-69).</summary>
    public bool ClauseKeywords { get; init; } = true;

    /// <summary>Typing ' adds the closing quote (SSM-67).</summary>
    public bool CloseQuotes { get; init; } = true;

    /// <summary>Execute asks before running UPDATE or DELETE without WHERE.</summary>
    public bool WhereSafetyCheck { get; init; } = true;

    /// <summary>SSMS's Refresh Local Cache (Ctrl+Shift+R) also reloads the SSMS Helper schema.</summary>
    public bool RefreshWithIntelliSense { get; init; } = true;

    /// <summary>Execute with CREATE / ALTER / DROP reloads the schema afterwards (SSM-52 part 1).</summary>
    public bool ReloadAfterDdl { get; init; } = true;

    /// <summary>Minutes before a loaded schema is refreshed in the background, kept within 1 minute and 1 day.</summary>
    public int SchemaCacheMinutes { get; init; } = DefaultSchemaCacheMinutes;

    /// <summary>Copy with every value inside its allowed range.</summary>
    public HelperSettings Normalized() => this with
    {
        SchemaCacheMinutes = Math.Min(MaxSchemaCacheMinutes, Math.Max(MinSchemaCacheMinutes, SchemaCacheMinutes)),
        DefaultTableHints = TableHints.TryNormalize(DefaultTableHints, out var hints) ? hints : string.Empty,
    };

    public IReadOnlyDictionary<string, string> ToValues() => new Dictionary<string, string>
    {
        [nameof(CompletionList)] = Format(CompletionList),
        [nameof(AutoTableAliases)] = Format(AutoTableAliases),
        [nameof(AutoTableHints)] = Format(AutoTableHints),
        [nameof(DefaultTableHints)] = DefaultTableHints,
        [nameof(AutoInsertJoinConditions)] = Format(AutoInsertJoinConditions),
        [nameof(Snippets)] = Format(Snippets),
        [nameof(JoinAutoOpen)] = Format(JoinAutoOpen),
        [nameof(InsertHelper)] = Format(InsertHelper),
        [nameof(StarExpansion)] = Format(StarExpansion),
        [nameof(ExecHelper)] = Format(ExecHelper),
        [nameof(ScriptObject)] = Format(ScriptObject),
        [nameof(CopyAsInsert)] = Format(CopyAsInsert),
        [nameof(ClauseKeywords)] = Format(ClauseKeywords),
        [nameof(CloseQuotes)] = Format(CloseQuotes),
        [nameof(WhereSafetyCheck)] = Format(WhereSafetyCheck),
        [nameof(RefreshWithIntelliSense)] = Format(RefreshWithIntelliSense),
        [nameof(ReloadAfterDdl)] = Format(ReloadAfterDdl),
        [nameof(SchemaCacheMinutes)] = SchemaCacheMinutes.ToString(CultureInfo.InvariantCulture),
    };

    /// <param name="get">Stored value for a name, or null when it was never saved.</param>
    public static HelperSettings FromValues(Func<string, string?> get) => new HelperSettings
    {
        CompletionList = ReadBool(get, nameof(CompletionList), Default.CompletionList),
        AutoTableAliases = ReadBool(get, nameof(AutoTableAliases), Default.AutoTableAliases),
        AutoTableHints = ReadBool(get, nameof(AutoTableHints), Default.AutoTableHints),
        DefaultTableHints = get(nameof(DefaultTableHints)) ?? Default.DefaultTableHints,
        AutoInsertJoinConditions = ReadBool(get, nameof(AutoInsertJoinConditions), Default.AutoInsertJoinConditions),
        Snippets = ReadBool(get, nameof(Snippets), Default.Snippets),
        JoinAutoOpen = ReadBool(get, nameof(JoinAutoOpen), Default.JoinAutoOpen),
        InsertHelper = ReadBool(get, nameof(InsertHelper), Default.InsertHelper),
        StarExpansion = ReadBool(get, nameof(StarExpansion), Default.StarExpansion),
        ExecHelper = ReadBool(get, nameof(ExecHelper), Default.ExecHelper),
        ScriptObject = ReadBool(get, nameof(ScriptObject), Default.ScriptObject),
        CopyAsInsert = ReadBool(get, nameof(CopyAsInsert), Default.CopyAsInsert),
        ClauseKeywords = ReadBool(get, nameof(ClauseKeywords), Default.ClauseKeywords),
        CloseQuotes = ReadBool(get, nameof(CloseQuotes), Default.CloseQuotes),
        WhereSafetyCheck = ReadBool(get, nameof(WhereSafetyCheck), Default.WhereSafetyCheck),
        RefreshWithIntelliSense = ReadBool(get, nameof(RefreshWithIntelliSense), Default.RefreshWithIntelliSense),
        ReloadAfterDdl = ReadBool(get, nameof(ReloadAfterDdl), Default.ReloadAfterDdl),
        SchemaCacheMinutes = int.TryParse(get(nameof(SchemaCacheMinutes)), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes)
            ? minutes
            : Default.SchemaCacheMinutes,
    }.Normalized();

    private static string Format(bool value) => value ? "true" : "false";

    private static bool ReadBool(Func<string, string?> get, string name, bool fallback) =>
        bool.TryParse(get(name), out var value) ? value : fallback;
}
