using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SsmsHelper.Core.Settings;

namespace SsmsHelper.Options;

/// <summary>Tools > Options > SSMS Helper > General. Reads and writes through <see cref="SettingsStore"/>.</summary>
[Guid("6F1D0B57-3C1E-4C59-9A61-2E7B7C5D9A43")]
public sealed class GeneralOptionsPage : DialogPage
{
    private const string Helpers = "Helpers";
    private const string Safety = "Safety";
    private const string Schema = "Schema";

    [Category(Helpers)]
    [DisplayName("Completion list")]
    [Description("Our fast list: tables, views and table functions after FROM / JOIN / INTO / UPDATE, procedures after EXEC, columns after UPDATE ... SET and in WHERE, keywords after SELECT *. Everywhere else, and when this is off, SSMS's own list.")]
    [DefaultValue(true)]
    public bool CompletionList { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("Automatically generate table aliases")]
    [Description("Add a unique alias when you pick a table or view in FROM or JOIN. Needs the SSMS Helper completion list.")]
    [DefaultValue(false)]
    public bool AutoTableAliases { get; set; }

    [Category(Helpers)]
    [DisplayName("Automatically insert table hints")]
    [Description("Add the default table hints when you pick an eligible table or view in a SELECT query. Needs the SSMS Helper completion list.")]
    [DefaultValue(false)]
    public bool AutoTableHints { get; set; }

    [Category(Helpers)]
    [DisplayName("Default table hints")]
    [Description("Comma-separated table hint keywords, such as NOLOCK, NOWAIT. Leave blank to insert no hints. NOLOCK permits dirty and potentially inconsistent reads.")]
    [DefaultValue(HelperSettings.DefaultTableHintList)]
    public string DefaultTableHints { get; set; } = HelperSettings.DefaultTableHintList;

    [Category(Helpers)]
    [DisplayName("Automatically insert unambiguous JOIN conditions")]
    [Description("When a JOIN table or view gets an automatic alias, insert ON if exactly one distinct foreign-key condition matches.")]
    [DefaultValue(false)]
    public bool AutoInsertJoinConditions { get; set; }

    [Category(Helpers)]
    [DisplayName("Keyword list for the next clause")]
    [Description("Typing a word where a keyword comes next lists the keywords: gr gives GROUP BY after a table, or gives OR / ORDER BY after a condition, li gives LIKE after a column. Needs the completion list.")]
    [DefaultValue(true)]
    public bool ClauseKeywords { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("Snippets")]
    [Description("Tab expands snippet shortcuts such as ssf, ii, upd, df and bt.")]
    [DefaultValue(true)]
    public bool Snippets { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("JOIN list opens automatically")]
    [Description("Open the list of ON conditions after \"JOIN table alias \" and after \"ON \". The Suggest Join command works either way.")]
    [DefaultValue(true)]
    public bool JoinAutoOpen { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("INSERT helper")]
    [Description("Tab or Shift+Enter (or an IntelliSense pick) after \"INSERT INTO table\" writes the columns and VALUES.")]
    [DefaultValue(true)]
    public bool InsertHelper { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("Expand SELECT *")]
    [Description("Tab or Shift+Enter right after the * in \"SELECT * FROM ...\" writes the column list.")]
    [DefaultValue(true)]
    public bool StarExpansion { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("EXEC helper")]
    [Description("Tab or Shift+Enter (or an IntelliSense pick) after \"EXEC procedure\" writes its parameters.")]
    [DefaultValue(true)]
    public bool ExecHelper { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("F12 scripts the object")]
    [Description("F12 on a procedure, view, function or trigger opens its ALTER script, on a table its CREATE script, in a new query window.")]
    [DefaultValue(true)]
    public bool ScriptObject { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("Copy as INSERT")]
    [Description("Results grid right-click: Copy as INSERT puts INSERT statements for the selected cells on the clipboard, with identity values (SET IDENTITY_INSERT) or without identity columns.")]
    [DefaultValue(true)]
    public bool CopyAsInsert { get; set; } = true;

    [Category(Helpers)]
    [DisplayName("Close quotes")]
    [Description("Typing ' adds the closing quote and puts the cursor between them. Typing ' before the closing quote steps over it; Backspace right after removes both.")]
    [DefaultValue(true)]
    public bool CloseQuotes { get; set; } = true;

    [Category(Safety)]
    [DisplayName("Ask before UPDATE or DELETE without WHERE")]
    [Description("Execute (F5, Ctrl+E) asks for confirmation when the script has an UPDATE or DELETE without WHERE.")]
    [DefaultValue(true)]
    public bool WhereSafetyCheck { get; set; } = true;

    [Category(Schema)]
    [DisplayName("Ctrl+Shift+R also reloads the schema")]
    [Description("SSMS's Refresh Local Cache (Edit > IntelliSense, Ctrl+Shift+R) also reloads the SSMS Helper schema of the window's database.")]
    [DefaultValue(true)]
    public bool RefreshWithIntelliSense { get; set; } = true;

    [Category(Schema)]
    [DisplayName("Reload the schema after CREATE / ALTER / DROP")]
    [Description("Executing a script that creates, alters, drops or renames a table, view, procedure or function reloads the SSMS Helper schema of that database a moment later.")]
    [DefaultValue(true)]
    public bool ReloadAfterDdl { get; set; } = true;

    [Category(Schema)]
    [DisplayName("Schema cache minutes")]
    [Description("How long a loaded schema is used before it is refreshed in the background (1 to 1440). Refresh Schema reloads at once.")]
    [DefaultValue(HelperSettings.DefaultSchemaCacheMinutes)]
    public int SchemaCacheMinutes { get; set; } = HelperSettings.DefaultSchemaCacheMinutes;

    public override void LoadSettingsFromStorage()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var settings = SettingsStore.Current;
        CompletionList = settings.CompletionList;
        AutoTableAliases = settings.AutoTableAliases;
        AutoTableHints = settings.AutoTableHints;
        DefaultTableHints = settings.DefaultTableHints;
        AutoInsertJoinConditions = settings.AutoInsertJoinConditions;
        Snippets = settings.Snippets;
        JoinAutoOpen = settings.JoinAutoOpen;
        InsertHelper = settings.InsertHelper;
        StarExpansion = settings.StarExpansion;
        ExecHelper = settings.ExecHelper;
        ScriptObject = settings.ScriptObject;
        CopyAsInsert = settings.CopyAsInsert;
        ClauseKeywords = settings.ClauseKeywords;
        CloseQuotes = settings.CloseQuotes;
        WhereSafetyCheck = settings.WhereSafetyCheck;
        RefreshWithIntelliSense = settings.RefreshWithIntelliSense;
        ReloadAfterDdl = settings.ReloadAfterDdl;
        SchemaCacheMinutes = settings.SchemaCacheMinutes;
    }

    protected override void OnApply(PageApplyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!TableHints.TryNormalize(DefaultTableHints, out var hints))
        {
            e.ApplyBehavior = ApplyKind.Cancel;
            VsShellUtilities.ShowMessageBox(ServiceProvider.GlobalProvider,
                "Enter supported table hint keywords separated by commas, such as NOLOCK, NOWAIT. Remove duplicates, conflicting hints and arguments, or leave the field blank.",
                "SSMS Helper", OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK,
                OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            return;
        }

        DefaultTableHints = hints;
        base.OnApply(e);
    }

    public override void SaveSettingsToStorage()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        SettingsStore.Save(new HelperSettings
        {
            CompletionList = CompletionList,
            AutoTableAliases = AutoTableAliases,
            AutoTableHints = AutoTableHints,
            DefaultTableHints = DefaultTableHints,
            AutoInsertJoinConditions = AutoInsertJoinConditions,
            Snippets = Snippets,
            JoinAutoOpen = JoinAutoOpen,
            InsertHelper = InsertHelper,
            StarExpansion = StarExpansion,
            ExecHelper = ExecHelper,
            ScriptObject = ScriptObject,
            CopyAsInsert = CopyAsInsert,
            ClauseKeywords = ClauseKeywords,
            CloseQuotes = CloseQuotes,
            WhereSafetyCheck = WhereSafetyCheck,
            RefreshWithIntelliSense = RefreshWithIntelliSense,
            ReloadAfterDdl = ReloadAfterDdl,
            SchemaCacheMinutes = SchemaCacheMinutes,
        });

        // Show the stored (range-checked) value next time the page opens.
        SchemaCacheMinutes = SettingsStore.Current.SchemaCacheMinutes;
    }
}
