using SsmsHelper.Core.Joins;

namespace SsmsHelper.Core.Tests.Joins;

public class JoinContextAnalyzerTests
{
    /// <summary>"|" marks the caret and is removed before analysis.</summary>
    private static JoinContext? Analyze(string marked)
    {
        var caret = marked.IndexOf('|');
        return JoinContextAnalyzer.Analyze(marked.Remove(caret, 1), caret);
    }

    private static string Describe(TableReference r) => r.AliasText is null ? r.FullText : $"{r.FullText} {r.AliasText}";

    [Theory]
    [InlineData("SELECT * FROM dbo.Customers c LEFT JOIN dbo.Orders o | INNER JOIN dbo.Payments p ON p.OrderId = o.Id ON c.Id = o.CustomerId")]
    [InlineData("SELECT * FROM dbo.Customers c LEFT JOIN dbo.Orders o | /* hint */ INNER MERGE JOIN dbo.Payments p ON p.OrderId = o.Id ON c.Id = o.CustomerId")]
    [InlineData("SELECT * FROM dbo.Customers c JOIN dbo.Orders o | ON o.CustomerId = c.Id")]
    public void DoesNotOfferAnotherOnBeforeExistingJoinSyntax(string query)
    {
        Assert.Null(Analyze(query));
    }

    [Fact]
    public void NestedJoinInParens()
    {
        var context = Analyze("SELECT * FROM dbo.A a LEFT JOIN (dbo.B b INNER JOIN dbo.C c |");

        Assert.NotNull(context);
        Assert.Equal(JoinContextKind.AfterJoinTarget, context.Kind);
        Assert.Equal("dbo.C c", Describe(context.Target));
        Assert.Equal("ON ", context.Prefix);
    }

    [Fact]
    public void JoinAfterForSystemTime()
    {
        var context = Analyze("SELECT * FROM dbo.T FOR SYSTEM_TIME AS OF @d t JOIN dbo.U u |");

        Assert.NotNull(context);
        Assert.Equal(JoinContextKind.AfterJoinTarget, context.Kind);
        Assert.Equal("dbo.U u", Describe(context.Target));
        Assert.Equal("ON ", context.Prefix);
    }

    [Fact]
    public void NewJoinAboveExistingJoin()
    {
        var context = Analyze("SELECT * FROM dbo.Orders o\nJOIN dbo.Customers c |\nLEFT JOIN dbo.Items i ON i.OrderId = o.Id");

        Assert.NotNull(context);
        Assert.Equal(JoinContextKind.AfterJoinTarget, context.Kind);
        Assert.Equal("dbo.Customers c", Describe(context.Target));
        Assert.Equal("dbo.Orders o", Describe(Assert.Single(context.Previous)));
        Assert.Equal("ON ", context.Prefix);
    }

    [Theory]
    [InlineData(1999, "WHERE x = 1")]
    [InlineData(2000, "")]
    [InlineData(2001, "WHERE x = 1")]
    public void ExhaustedLookAheadDoesNotImplyOn(int spaces, string suffix)
    {
        var context = Analyze("SELECT * FROM dbo.A a JOIN dbo.B b |" + new string(' ', spaces) + suffix);

        Assert.NotNull(context);
        Assert.Equal("ON ", context.Prefix);
    }

    [Theory]
    [InlineData("ON b.AId = a.Id")]
    [InlineData("JOIN C c ON c.BId = b.Id ON b.AId = a.Id")]
    public void ExistingOnBelongsToCurrentJoin(string suffix)
    {
        Assert.Null(Analyze("SELECT * FROM A a JOIN B b |\n" + suffix));
    }

    [Theory]
    [InlineData("SELECT * FROM ((B b JOIN C c |))")]
    [InlineData("SELECT * FROM A a JOIN (X x JOIN (B b JOIN C c |) ON x.Id = b.Id) ON x.Id = a.Id")]
    [InlineData("SELECT * FROM A a WHERE EXISTS (SELECT 1 FROM B b JOIN C c |)")]
    [InlineData("SELECT * FROM A a\nGO\nSELECT * FROM X x, (B b JOIN C c |")]
    public void OnlyTheLocalLeftOperandIsInScope(string marked)
    {
        var context = Analyze(marked);

        Assert.NotNull(context);
        Assert.Equal("C c", Describe(context.Target));
        Assert.Equal("B b", Describe(Assert.Single(context.Previous)));
    }

    [Theory]
    [InlineData("FROM X x JOIN ((A a JOIN B b ON b.Id = a.Id) JOIN C c |) ON x.Id = c.Id")]
    [InlineData("FROM (A a JOIN B b ON b.Id = a.Id) JOIN C c |")]
    public void CompletedJoinGroupSuppliesItsVisibleOperands(string marked)
    {
        var context = Analyze(marked);
        Assert.NotNull(context);
        Assert.Equal(new[] { "A a", "B b" }, context.Previous.Select(Describe));
    }

    [Theory]
    [InlineData("AS OF @date")]
    [InlineData("FROM @first TO @last")]
    [InlineData("BETWEEN '2025-01-01' AND '2026-01-01'")]
    [InlineData("CONTAINED IN (@first, @last)")]
    [InlineData("ALL")]
    public void TemporalClausePrecedesTheAlias(string period)
    {
        var context = Analyze($"SELECT * FROM T FOR SYSTEM_TIME {period} AS [old] WITH (NOLOCK)\nJOIN U u ON |");

        Assert.NotNull(context);
        Assert.Equal(JoinContextKind.AfterOn, context.Kind);
        Assert.Equal("T [old]", Describe(Assert.Single(context.Previous)));
    }

    [Theory]
    [InlineData("INNER HASH JOIN C c ON c.Id = a.Id")]
    [InlineData("RIGHT OUTER LOOP JOIN C c ON c.Id = a.Id")]
    [InlineData("FULL OUTER JOIN C c WITH (INDEX(ix, iy)) ON c.Id = a.Id")]
    [InlineData("CROSS JOIN C c")]
    [InlineData("LEFT /* ON */ JOIN C c ON EXISTS (SELECT 1 FROM D JOIN E ON D.Id = E.Id)")]
    [InlineData("JOIN C c ON c.Id = a.Id -- ON b.Id = a.Id\nGO\nSET NOCOUNT ON")]
    [InlineData("JOIN C c ON c.Id = a.Id; SET NOCOUNT ON")]
    [InlineData("JOIN C c ON c.Id = a.Id\nMERGE INTO D USING E ON D.Id = E.Id")]
    [InlineData("JOIN C c ON c.Id = a.Id\nCREATE INDEX ix ON D (Id)")]
    [InlineData("LEFT JOIN C FOR SYSTEM_TIME AS OF")]
    [InlineData("JOIN C c ON c.Id = a.Id, D d JOIN E e ON e.Id = d.Id")]
    [InlineData("JOIN C c ON c.Name = 'ON' LEFT JOIN D d ON d.Id = c.Id")]
    public void LaterJoinsDoNotSupplyTheCurrentOn(string suffix)
    {
        var context = Analyze("SELECT * FROM A a LEFT JOIN B b |\n" + suffix);

        Assert.NotNull(context);
        Assert.Equal("B b", Describe(context.Target));
        Assert.Equal("A a", Describe(Assert.Single(context.Previous)));
    }

    [Theory]
    [InlineData("INNER REMOTE JOIN C c JOIN D d ON d.Id = c.Id ON c.Id = b.Id ON a.Id = b.Id")]
    [InlineData("CROSS JOIN C c ON c.Id = a.Id")]
    [InlineData("JOIN (C c JOIN D d ON d.Id = c.Id) ON c.Id = b.Id ON b.Id = a.Id")]
    [InlineData("JOIN C FOR SYSTEM_TIME AS OF @d c ON c.Id = b.Id ON b.Id = a.Id")]
    [InlineData("/* before */ ON b.Id = a.Id")]
    [InlineData("WITH (NOLOCK) ON b.Id = a.Id")]
    [InlineData("(NOLOCK) ON b.Id = a.Id")]
    [InlineData("INNER JOIN C c ON c.Output = b.Id ON a.Id = b.Id")]
    [InlineData("INNER JOIN C c ON Output = b.Id ON a.Id = b.Id")]
    public void PreservesFollowingHintsAndNestedConditions(string suffix)
    {
        Assert.Null(Analyze("SELECT * FROM A a JOIN B b |" + suffix));
    }

    [Theory]
    [InlineData(1998, "ON b.Id = a.Id", false)]
    [InlineData(1998, "ONLY", true)]
    [InlineData(1999, "ON b.Id = a.Id", true)]
    [InlineData(2000, "ON b.Id = a.Id", true)]
    public void OnlyACompleteOnWithinTheWindowSuppressesSuggestions(int spaces, string suffix, bool offer)
    {
        var context = Analyze("FROM A a JOIN B b |" + new string(' ', spaces) + suffix);
        Assert.Equal(offer, context is not null);
    }

    [Theory]
    [InlineData("FROM A a JOIN B b WITH (NOLOCK) | ON b.Id = a.Id")]
    [InlineData("FROM A a JOIN B b WITH (INDEX(ix) |")]
    [InlineData("FROM A a JOIN B b WITH () |")]
    [InlineData("FROM A a JOIN B b WITH (NOLOCK,) |")]
    [InlineData("FROM A a JOIN B AS |")]
    [InlineData("FROM A a JOIN B | FOR SYSTEM_TIME ALL b ON a.Id = b.Id")]
    [InlineData("FROM A a JOIN B b (unrelated) |")]
    [InlineData("FROM A a WHERE EXISTS (SELECT 1 JOIN B b |")]
    [InlineData("FROM A a FOR XML AUTO JOIN B b |")]
    public void NoJoinForIncompleteHintsOrUnrelatedClauses(string marked)
    {
        Assert.Null(Analyze(marked));
    }

    [Fact]
    public void AfterOn_WithSpace()
    {
        var context = Analyze("SELECT * FROM dbo.Customers c JOIN dbo.Orders o ON |")!;

        Assert.Equal(JoinContextKind.AfterOn, context.Kind);
        Assert.Equal("dbo.Orders o", Describe(context.Target));
        Assert.Equal(new[] { "dbo.Customers c" }, context.Previous.Select(Describe));
        Assert.Equal("", context.Prefix);
        Assert.Equal("", context.FilterText);
    }

    [Fact]
    public void AfterOn_WithoutSpace_AddsOne()
    {
        var context = Analyze("FROM Customers c JOIN Orders o ON|")!;

        Assert.Equal(JoinContextKind.AfterOn, context.Kind);
        Assert.Equal(" ", context.Prefix);
    }

    [Fact]
    public void AfterOn_PartlyTypedName_BecomesTheFilter()
    {
        const string sql = "FROM Customers c JOIN Orders o ON o.Cu|";
        var context = Analyze(sql)!;

        Assert.Equal(JoinContextKind.AfterOn, context.Kind);
        Assert.Equal("o.Cu", context.FilterText);
        Assert.Equal(sql.IndexOf("o.Cu", StringComparison.Ordinal), context.ReplaceStart);
    }

    [Fact]
    public void AfterJoinTarget_WithAlias()
    {
        var context = Analyze("FROM Customers c INNER JOIN Orders AS o |")!;

        Assert.Equal(JoinContextKind.AfterJoinTarget, context.Kind);
        Assert.Equal("o", context.Target.AliasText);
        Assert.Equal("ON ", context.Prefix);
    }

    [Fact]
    public void AfterJoinTarget_DirectlyAfterName_AddsSpace()
    {
        var context = Analyze("FROM Customers c LEFT OUTER JOIN Orders|")!;

        Assert.Equal(JoinContextKind.AfterJoinTarget, context.Kind);
        Assert.Null(context.Target.AliasText);
        Assert.Equal(" ON ", context.Prefix);
    }

    [Theory]
    [InlineData("SELECT * FROM Customers c|")]                                  // no JOIN
    [InlineData("FROM Customers c JOIN |")]                                     // table not typed yet
    [InlineData("FROM Customers c JOIN dbo.|")]                                 // still typing the name
    [InlineData("FROM Customers c JOIN Orders o ON o.CustomerId = |")]         // condition under way
    [InlineData("FROM Customers c JOIN Orders o ON o.CustomerId = c.CustomerId |")]
    [InlineData("FROM Customers c JOIN Orders o WHERE |")]
    [InlineData("FROM Customers c JOIN (SELECT 1 AS x) d ON |")]                // derived target
    [InlineData("FROM Customers c CROSS JOIN Orders o|")]
    [InlineData("FROM Customers c CROSS JOIN Orders o |")]
    [InlineData("FROM Customers c JOIN Orders o ON 'x|")]                       // inside a string
    [InlineData("-- FROM Customers c JOIN Orders o ON |")]                      // inside a comment
    public void NoContext(string marked)
    {
        Assert.Null(Analyze(marked));
    }

    [Fact]
    public void ThreePartAndBracketedNames()
    {
        var context = Analyze("FROM Shop.dbo.[Order Lines] ol JOIN [Shop]..[Orders] o ON |")!;

        Assert.Equal("dbo", context.Previous[0].Schema);
        Assert.Equal("Order Lines", context.Previous[0].Name);
        Assert.Equal("[Order Lines]", context.Previous[0].NameText);
        Assert.Null(context.Target.Schema);
        Assert.Equal("Orders", context.Target.Name);
    }

    [Fact]
    public void OnConditionOnlySeesTheJoinedTreeAfterTheLastComma()
    {
        var context = Analyze("FROM a WITH (NOLOCK), b AS bb JOIN (SELECT 1 AS x) d ON 1 = 1 JOIN c ON |")!;

        Assert.Equal(new[] { "b bb", " d" }, context.Previous.Select(Describe));
        Assert.True(context.Previous[1].IsDerived);
        Assert.Equal("c", context.Target.Name);
    }

    [Fact]
    public void JoinConditionsOfEarlierJoins_DoNotConfuse()
    {
        var context = Analyze("FROM a JOIN b ON a.Id = b.AId AND (b.X > 1) LEFT JOIN c ON |")!;

        Assert.Equal(new[] { "a", "b" }, context.Previous.Select(Describe));
        Assert.Equal("c", context.Target.Name);
    }

    [Fact]
    public void Subquery_UsesOnlyItsOwnTables()
    {
        var context = Analyze("SELECT * FROM outerTable x WHERE EXISTS (SELECT 1 FROM a JOIN b ON |")!;

        Assert.Equal(new[] { "a" }, context.Previous.Select(Describe));
    }

    [Fact]
    public void AfterSubqueryAtSameLevel_UsesOuterTables()
    {
        var context = Analyze("SELECT * FROM a JOIN (SELECT x FROM inner1 JOIN inner2 ON 1 = 1) d ON d.x = a.x JOIN b ON |")!;

        Assert.Equal(new[] { "a", " d" }, context.Previous.Select(Describe));
        Assert.Equal("b", context.Target.Name);
    }

    [Fact]
    public void Union_UsesOnlyTheCurrentBranch()
    {
        var context = Analyze("SELECT * FROM a JOIN b ON a.x = b.x UNION ALL SELECT * FROM c JOIN d ON |")!;

        Assert.Equal(new[] { "c" }, context.Previous.Select(Describe));
    }

    [Fact]
    public void PreviousStatements_AreIgnored()
    {
        Assert.Equal(new[] { "c" }, Analyze("SELECT * FROM a; SELECT * FROM c JOIN d ON |")!.Previous.Select(Describe));
        Assert.Equal(new[] { "c" }, Analyze("SELECT * FROM a\nGO\nSELECT * FROM c JOIN d ON |")!.Previous.Select(Describe));
    }

    [Fact]
    public void UpdateFrom_IsSupported()
    {
        var context = Analyze("UPDATE o SET Total = 0 FROM Orders o JOIN Customers c ON |")!;

        Assert.Equal(new[] { "Orders o" }, context.Previous.Select(Describe));
        Assert.Equal("Customers", context.Target.Name);
    }

    [Fact]
    public void CteBody_IsItsOwnScope()
    {
        var context = Analyze("WITH x AS (SELECT * FROM a JOIN b ON |")!;

        Assert.Equal(new[] { "a" }, context.Previous.Select(Describe));
    }
}
