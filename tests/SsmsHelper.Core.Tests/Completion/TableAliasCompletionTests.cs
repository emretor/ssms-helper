using SsmsHelper.Core.Completion;
using SsmsHelper.Core.Editor;
using SsmsHelper.Core.Joins;
using SsmsHelper.Core.Metadata;
using SsmsHelper.Core.Settings;
using SsmsHelper.Core.Snippets;
using SsmsHelper.Core.Tests.Metadata;

namespace SsmsHelper.Core.Tests.Completion;

public class TableAliasCompletionTests
{
    [Theory]
    [InlineData("Customers", "c")]
    [InlineData("CustomerAddresses", "ca")]
    [InlineData("OrderDetails", "od")]
    [InlineData("SalesOrderItems", "soi")]
    [InlineData("UserRolePermissions", "urp")]
    [InlineData("customer_addresses", "ca")]
    [InlineData("CUSTOMER_ADDRESSES", "ca")]
    [InlineData("CUSTOMERS", "c")]
    [InlineData("customerAddresses", "ca")]
    [InlineData("Customer", "c")]
    [InlineData("dbo.Customers", "c")]
    [InlineData("Warehouse..Customers", "c")]
    [InlineData("[Warehouse].[dbo].[Order Details]", "od")]
    [InlineData("[dbo].[Order]]Details]", "od")]
    [InlineData("[dbo].[Order.Details]", "od")]
    [InlineData("CustomerAddressHistory", "cah")]
    [InlineData("APIClients", "ac")]
    [InlineData("customerAPIClients", "cac")]
    [InlineData("[2025 Orders]", "o")]
    [InlineData("[123]", "t")]
    [InlineData("[Gönderi Adresleri]", "ga")]
    [InlineData("OrderNumbers", "on2")]
    [InlineData("IdNumbers", "in2")]
    [InlineData("GroupOrders", "go2")]
    public void UsesValidLowercaseInitials(string name, string alias)
    {
        Assert.Equal(new TableCompletionCommit(alias), Plan("SELECT * FROM |", name));
    }

    [Theory]
    [InlineData("JOIN")]
    [InlineData("INNER JOIN")]
    [InlineData("LEFT JOIN")]
    [InlineData("RIGHT OUTER JOIN")]
    [InlineData("FULL OUTER JOIN")]
    [InlineData("INNER HASH JOIN")]
    [InlineData("INNER MERGE JOIN")]
    public void JoinsCanSuggestOnWithoutAnyTrailingSpace(string join)
    {
        var plan = Plan($"SELECT * FROM dbo.Orders o {join} |");
        Assert.NotNull(plan);
        Assert.Equal("c", plan.Alias);
        Assert.Equal("c", plan.Join?.Target.AliasText);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Customers C JOIN |")]
    [InlineData("SELECT * FROM dbo.Customers [C] JOIN |")]
    [InlineData("SELECT * FROM dbo.Customers \"C\" JOIN |")]
    [InlineData("SELECT * FROM dbo.Other c1 JOIN | ON 1 = 1 JOIN dbo.Customers c ON 1 = 1")]
    [InlineData("SELECT * FROM | INNER JOIN (SELECT 1 AS Id) AS [C] ON 1 = 1")]
    [InlineData("SELECT * FROM @Rows AS c JOIN |")]
    [InlineData("SELECT * FROM dbo.Roles r OUTER APPLY dbo.GetGroups(r.Id) c JOIN |")]
    [InlineData("SELECT * FROM dbo.T c JOIN | ON 1 = 1 CROSS JOIN dbo.U u")]
    [InlineData("SELECT * FROM |, dbo.T AS c")]
    [InlineData("SELECT * FROM [C] JOIN |")]
    public void AvoidsExistingQualifiersInEitherDirection(string query)
    {
        Assert.Equal("c2", Plan(query)?.Alias);
    }

    [Fact]
    public void SelfJoinSkipsOccupiedSuffixes()
    {
        const string query = "SELECT * FROM dbo.Customers c JOIN dbo.Customers C2 ON c.Id = C2.ParentId JOIN |";
        Assert.Equal("c3", Plan(query)?.Join?.Target.AliasText);
        Assert.Equal("on3", Plan("SELECT * FROM dbo.T on2 JOIN |", "dbo.OrderNumbers")?.Alias);
    }

    [Theory]
    [InlineData("SELECT * FROM\ndbo.SalesOrders so, ", "salesorderli", "dbo.SalesOrderLines", "sol")]
    [InlineData("SELECT * FROM dbo.SalesOrders so, ", "dbo.SalesOr", "dbo.SalesOrders", "so2")]
    [InlineData("SELECT * FROM dbo.SalesOrders so,", "", "dbo.SalesOrders", "so2")]
    public void CommitsAnAliasAfterAFromListComma(string prefix, string partial, string name, string alias)
    {
        var (text, plan) = Commit(prefix + partial, name);

        Assert.Equal(prefix + name + " " + alias, text);
        Assert.Equal(new TableCompletionCommit(alias), plan);
    }

    [Fact]
    public void ChecksAliasesBeyondTheCompletionsTypingWindow()
    {
        var comment = new string('x', CompletionContextAnalyzer.Window);
        var query = $"SELECT * FROM dbo.Customers c /* {comment} */ JOIN |";
        Assert.Equal("c2", Plan(query)?.Alias);
    }

    [Theory]
    [InlineData("SELECT * FROM | WHERE EXISTS (SELECT 1 FROM Customers c)")]
    [InlineData("SELECT * FROM (SELECT * FROM Customers c) d JOIN |")]
    [InlineData("WITH q AS (SELECT * FROM Customers c) SELECT * FROM |")]
    [InlineData("SELECT * FROM Customers c UNION ALL SELECT * FROM |")]
    [InlineData("SELECT * FROM | UNION ALL SELECT * FROM Customers c")]
    [InlineData("SELECT * FROM Customers c; SELECT * FROM |; SELECT * FROM Customers c")]
    [InlineData("SELECT * FROM Customers c\r\nGO 2\r\nSELECT * FROM |\r\nGO\r\nSELECT * FROM Customers c")]
    [InlineData("SELECT * FROM Customers c\nSELECT * FROM |\nSELECT * FROM Customers c")]
    [InlineData("SELECT CASE WHEN 1 = 1 THEN 'FROM Customers c' ELSE 'GO;' END FROM /* AS c */ |")]
    [InlineData("SELECT * FROM | -- JOIN Customers c\nWHERE Note = N'JOIN Customers c'")]
    public void OnlyCountsSourcesInTheCurrentQueryScope(string query)
    {
        Assert.Equal("c", Plan(query)?.Alias);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Other c WHERE EXISTS (SELECT 1 FROM |dbo.Cust| WHERE c.Id = 42)")]
    [InlineData("SELECT (SELECT MAX(Id) FROM |dbo.Cust| WHERE [C].Id = 42) FROM dbo.Other [C]")]
    [InlineData("SELECT * FROM dbo.Other c WHERE EXISTS (SELECT 1 WHERE EXISTS (SELECT 1 FROM | WHERE c.Id = 42))")]
    [InlineData("UPDATE dbo.c SET Active = 0 WHERE EXISTS (SELECT 1 FROM |dbo.Cust| WHERE c.Id = 42)")]
    [InlineData("DELETE FROM dbo.c WHERE EXISTS (SELECT 1 FROM |dbo.Cust| WHERE c.Id = 42)")]
    public void ReservesEnclosingQueryQualifiers(string query)
    {
        Assert.Equal("c2", Plan(query)?.Alias);
    }

    [Theory]
    [InlineData("MERGE dbo.Logs AS c USING dbo.Source AS s ON c.Id = s.Id WHEN MATCHED AND EXISTS (SELECT 1 FROM |dbo.Centr| WHERE c.Id = 42) THEN UPDATE SET Name = s.Name;")]
    [InlineData("MERGE dbo.Logs AS t USING dbo.Source AS c ON t.Id = c.Id WHEN MATCHED THEN UPDATE SET Name = (SELECT Name FROM |dbo.Centr| WHERE c.Id = 42);")]
    [InlineData("INSERT INTO dbo.Audit SELECT * FROM (MERGE dbo.Logs AS c USING dbo.Source AS s ON c.Id = s.Id WHEN MATCHED AND EXISTS (SELECT 1 FROM |dbo.Centr| WHERE c.Id = 42) THEN DELETE OUTPUT deleted.Id) audit;")]
    public void LeavesTheAliasAloneWhenMergeCanExposeCorrelatedQualifiers(string query)
    {
        Assert.Null(Plan(query, "dbo.Centres"));
    }

    [Theory]
    [InlineData("MERGE dbo.Logs AS c USING dbo.Source AS s ON c.Id = s.Id WHEN MATCHED THEN DELETE;\n")]
    [InlineData("SELECT 'MERGE', '[USE Archive]';\nGO 2 -- once per copy\n")]
    public void EarlierBatchesDoNotPreventAliasGeneration(string prefix)
    {
        Assert.Equal("c", Plan(prefix + "SELECT * FROM |", "dbo.Centres")?.Alias);
    }

    [Theory]
    [InlineData("SELECT Customers.Id FROM |dbo.Cust|")]
    [InlineData("SELECT dbo.[Customers].Id FROM |dbo.Cust|")]
    [InlineData("SELECT * FROM | WHERE Customers.Id = 1")]
    [InlineData("SELECT * FROM | WHERE EXISTS (SELECT 1 WHERE Customers.Id = 1)")]
    public void LeavesExistingTableQualifiersBound(string query)
    {
        Assert.Null(Plan(query));
    }

    [Theory]
    [InlineData("SELECT * FROM |dbo.Orders| AS [original alias]")]
    [InlineData("SELECT * FROM |dbo.Orders| manual")]
    [InlineData("SELECT * FROM |dbo.Orders|\n/* keep */ AS \"manual\"")]
    [InlineData("SELECT * FROM Orders o JOIN |dbo.Orders| AS")]
    [InlineData("SELECT * FROM Orders o JOIN |dbo.Orders| manual ON manual.Id = o.Id")]
    [InlineData("SELECT * FROM Orders o, |dbo.Orders| AS [original alias]")]
    public void PreservesExplicitAliases(string query)
    {
        Assert.Null(Plan(query));
    }

    [Theory]
    [InlineData("INSERT INTO |")]
    [InlineData("SELECT * INTO | FROM dbo.Orders")]
    [InlineData("DELETE FROM |")]
    [InlineData("DELETE TOP (5) FROM |")]
    [InlineData("DELETE | FROM dbo.Orders")]
    [InlineData("UPDATE |")]
    [InlineData("UPDATE dbo.Customers SET Name = 'test' FROM |")]
    [InlineData("MERGE INTO | USING dbo.Other AS o ON 1 = 1")]
    [InlineData("MERGE dbo.Other USING | ON 1 = 1")]
    [InlineData("DROP TABLE |")]
    [InlineData("ALTER TABLE |")]
    [InlineData("TRUNCATE TABLE |")]
    [InlineData("SELECT * FROM Orders o; REVOKE SELECT FROM |")]
    [InlineData("REVOKE GRANT OPTION FOR UPDATE, SELECT ON dbo.Orders FROM |")]
    [InlineData("REVOKE DELETE ON dbo.Orders FROM |")]
    [InlineData("SELECT * FROM Orders o WHERE o.Name IS DISTINCT FROM |")]
    [InlineData("SELECT * FROM Orders o CROSS APPLY |")]
    [InlineData("SELECT * FROM |()")]
    [InlineData("SELECT * FROM | FOR SYSTEM_TIME ALL")]
    [InlineData("SELECT * FROM | JOIN dbo.History FOR SYSTEM_TIME ALL AS c ON 1 = 1")]
    [InlineData("SELECT * FROM | CROSS JOIN OPENQUERY(other, 'SELECT * FROM dbo.T') c")]
    [InlineData("SELECT * FROM | CROSS APPLY OPENJSON(N'[]') WITH (Id int) c")]
    [InlineData("SELECT * FROM (Orders o JOIN Rates c ON o.Id = c.Id) JOIN |")]
    [InlineData("SELECT * FROM (Orders o JOIN Rates c ON o.Id = c.Id) WHERE EXISTS (SELECT 1 FROM | WHERE c.Id = 42)")]
    [InlineData("SELECT * FROM |dbo/* keep */.Cu|")]
    [InlineData("SELECT 'FROM |Cu|'")]
    [InlineData("SELECT * FROM [FROM |Cu|]")]
    [InlineData("SELECT 1 -- SELECT * FROM |Cu|")]
    [InlineData("/* SELECT * FROM |Cu| */")]
    [InlineData("/* nested /* comment */ SELECT * FROM |Cu| */")]
    public void UsesExistingCommitInUnsupportedOrAmbiguousContexts(string query)
    {
        Assert.Null(Plan(query));
    }

    [Theory]
    [InlineData("UPDATE dbo.Orders SET Note = '' FROM |", "c")]
    [InlineData("UPDATE TOP (10) PERCENT dbo.Orders SET Note = '' FROM |", "c")]
    [InlineData("DELETE FROM dbo.Orders FROM |", "c")]
    [InlineData("DELETE c FROM dbo.Orders o JOIN |", "c2")]
    public void HandlesReadSourcesWithoutChangingTheWriteTarget(string query, string alias)
    {
        Assert.Equal(alias, Plan(query)?.Alias);
    }

    [Theory]
    [InlineData("SELECT * FROM Orders o CROSS JOIN |")]
    [InlineData("SELECT * FROM Orders o JOIN | ON o.Id = c.Id")]
    [InlineData("SELECT * FROM Orders o JOIN | WITH (NOLOCK)")]
    public void CanAddAnAliasWithoutOpeningAnOnSuggestion(string query)
    {
        Assert.Equal(new TableCompletionCommit("c"), Plan(query));
    }

    [Fact]
    public void CrossJoinDoesNotOfferOnInTheCompletionList()
    {
        const string header = "SELECT * FROM dbo.Orders o CROSS JOIN dbo.Customers c";
        Assert.Null(CompletionContextAnalyzer.Analyze(header + " ", header.Length + 1));
        Assert.Null(CompletionContextAnalyzer.Analyze(header + " on", header.Length + 3));
    }

    [Theory]
    [InlineData(false, false, false, "dbo.Orders")]
    [InlineData(false, false, true, "dbo.Orders")]
    [InlineData(false, true, false, "dbo.Orders WITH (NOLOCK)")]
    [InlineData(false, true, true, "dbo.Orders WITH (NOLOCK)")]
    [InlineData(true, false, false, "dbo.Orders o")]
    [InlineData(true, false, true, "dbo.Orders o ON o.CustomerId = c.Id")]
    [InlineData(true, true, false, "dbo.Orders o WITH (NOLOCK)")]
    [InlineData(true, true, true, "dbo.Orders o WITH (NOLOCK) ON o.CustomerId = c.Id")]
    public async Task CombinesTheThreeAutomaticSettings(bool aliases, bool hints, bool join, string expected)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        const string prefix = "SELECT * FROM dbo.Customers c WITH (NOLOCK) INNER JOIN ";
        const string table = "dbo.Orders";
        var plan = Plan(prefix + "|dbo.Or|", table, enabled: aliases, schemaForAutoJoin: join ? schema : null,
            defaultHints: hints ? HelperSettings.Default.DefaultTableHints : null);

        Assert.Equal(expected, plan?.Replacement(table) ?? table);
        var grouped = Plan("SELECT * FROM dbo.Other x JOIN (dbo.Customers c WITH (NOLOCK) INNER JOIN |dbo.Or|) ON x.Id = c.Id",
            table, enabled: aliases, schemaForAutoJoin: join ? schema : null,
            defaultHints: hints ? HelperSettings.Default.DefaultTableHints : null);
        Assert.Equal(expected, grouped?.Replacement(table) ?? table);

        var text = prefix + expected + " ";
        var context = CompletionContextAnalyzer.Analyze(text, text.Length);
        Assert.Equal((aliases || hints) && !(aliases && join), JoinPopupRules.ListOpensOnTyping(context?.Join));
        if (aliases && !join)
        {
            Assert.Equal(prefix.Length + expected.Length, plan?.Join?.ReplaceStart);
        }
    }

    [Theory]
    [InlineData("SELECT * FROM |", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM dbo.Orders o, |", "[dbo].[Customer View]", "[dbo].[Customer View] WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM dbo.Customers c CROSS JOIN |", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM dbo.Orders o LEFT OUTER JOIN | ON 1 = 1", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM dbo.Orders o RIGHT JOIN | ON 1 = 1", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM dbo.Orders o FULL JOIN | ON 1 = 1", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT dbo.Customers.Id FROM |", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM (SELECT * FROM |) d", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT * FROM dbo.Orders WHERE EXISTS (SELECT 1 FROM |)", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("SELECT 1 UNION ALL SELECT Id FROM |", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("WITH q(Id) AS (SELECT Id FROM |) SELECT * FROM q", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    [InlineData("WITH q AS (SELECT 1), r AS (SELECT 1) SELECT * FROM |", "dbo.q", "dbo.q WITH (NOLOCK, NOWAIT)")]
    [InlineData("WITH q AS (SELECT 1) SELECT * FROM q UNION ALL SELECT * FROM |", "dbo.Customers", "dbo.Customers WITH (NOLOCK, NOWAIT)")]
    public void AddsCustomHintsToEligibleSources(string query, string table, string expected)
    {
        var plan = Plan(query, table, enabled: false, defaultHints: " nolock, nowait ");
        Assert.Equal(expected, plan?.Replacement(table));
        Assert.Null(plan?.Join);
        Assert.Null(plan?.ExistingAliasEnd);
    }

    [Theory]
    [InlineData(" c", " WHERE c.Id = 1", false)]
    [InlineData(" AS [my alias]", " ON [my alias].Id = o.Id", true)]
    [InlineData("\n/* keep */ AS [order]] alias]", " /* keep too */ ON 1 = 1", true)]
    [InlineData(" AS [NOLOCK]", " ON 1 = 1", false)]
    [InlineData(" AS NOLOCK", " ON 1 = 1", false)]
    public async Task HintsFollowTheExistingAliasAndPrecedeExistingOn(string alias, string tail, bool autoAlias)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        const string prefix = "SELECT * FROM dbo.Orders o JOIN ";
        const string partial = "[dbo].[Cust]";
        const string table = "[dbo].[Customers]";
        var plan = Plan(prefix + "|" + partial + "|" + alias + tail, table, enabled: autoAlias,
            schemaForAutoJoin: schema, defaultHints: "NOLOCK");

        Assert.NotNull(plan);
        Assert.Null(plan.Alias);
        Assert.Null(plan.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Equal(prefix.Length + partial.Length + alias.Length, plan.ExistingAliasEnd);
        var original = prefix + partial + alias + tail;
        var committed = original.Insert(plan.ExistingAliasEnd!.Value, plan.HintClause)
            .Remove(prefix.Length, partial.Length).Insert(prefix.Length, plan.Replacement(table));
        Assert.Equal(prefix + table + alias + " WITH (NOLOCK)" + tail, committed);
    }

    [Fact]
    public async Task HintsAndTheAutomaticConditionShareOnePlanWithCommaEdits()
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        const string prefix = "SELECT * FROM dbo.Customers c WITH (NOLOCK), dbo.Regions r WITH (NOLOCK) JOIN ";
        const string table = "dbo.Orders";
        var plan = Plan(prefix + "|dbo.Or|", table, schemaForAutoJoin: schema, defaultHints: "NOLOCK");

        Assert.NotNull(plan?.CommaEdits);
        Assert.Null(plan.Join);
        var committed = RewriteCommas(prefix + plan.Replacement(table), plan.CommaEdits);
        Assert.Equal("SELECT * FROM dbo.Customers c WITH (NOLOCK) CROSS JOIN dbo.Regions r WITH (NOLOCK)" +
                     " JOIN dbo.Orders o WITH (NOLOCK) ON o.CustomerId = c.Id", committed);
    }

    [Fact]
    public async Task HintedSelfJoinUsesAUniqueAliasAndAnchorsSuggestionsAfterHints()
    {
        var schema = await new SampleSchema()
            .Object(1, "dbo", "Customers").Column(1, 1, "Id", "int").PrimaryKey(1, "Id")
            .Column(1, 2, "ParentId", "int").ForeignKey(10, "FK_Parent", 1, 1, ("ParentId", "Id"))
            .LoadAsync();
        const string prefix = "SELECT * FROM dbo.Customers c WITH (NOLOCK) LEFT JOIN ";
        const string table = "dbo.Customers";
        var plan = Plan(prefix + "|dbo.Cust|", table, schemaForAutoJoin: schema, defaultHints: "NOLOCK");

        Assert.NotNull(plan?.Join);
        Assert.Equal("dbo.Customers c2 WITH (NOLOCK)", plan.Replacement(table));
        var text = prefix + plan.Replacement(table);
        Assert.Equal(text.Length, plan.Join.ReplaceStart);
        Assert.Equal("c2", JoinContextAnalyzer.Analyze(text, text.Length)?.Target.AliasText);
        Assert.Contains(JoinSuggester.Suggest(plan.Join, schema), s => s.Condition == "c2.ParentId = c.Id");
    }

    [Theory]
    [InlineData("SELECT * FROM | WITH (UPDLOCK)")]
    [InlineData("SELECT * FROM | WITH (UPDLOCK NOWAIT)")]
    [InlineData("SELECT * FROM | WITH (INDEX(IX_One, IX_Two))")]
    [InlineData("SELECT * FROM | AS u WITH (UPDLOCK)")]
    [InlineData("SELECT * FROM | AS u WITH (")]
    [InlineData("SELECT * FROM | WITH")]
    [InlineData("SELECT * FROM | (READPAST)")]
    [InlineData("SELECT * FROM | (INDEX = IX_One)")]
    [InlineData("SELECT * FROM | AS u (READPAST)")]
    [InlineData("SELECT * FROM | u (NOEXPAND)")]
    [InlineData("SELECT * FROM | OPTION (TABLE HINT (Customers, NOLOCK))")]
    [InlineData("SELECT * FROM | u (")]
    [InlineData("SELECT * FROM |() AS u")]
    [InlineData("SELECT * FROM |(1) AS u")]
    [InlineData("SELECT * FROM | (SELECT 1) AS u")]
    [InlineData("SELECT * FROM |@Customers|")]
    [InlineData("SELECT * FROM | FOR SYSTEM_TIME ALL")]
    [InlineData("SELECT * FROM | TABLESAMPLE (10 PERCENT)")]
    [InlineData("SELECT * FROM | AS")]
    [InlineData("SELECT * FROM | AS [unfinished")]
    [InlineData("SELECT * FROM | a b")]
    [InlineData("SELECT * FROM | ON 1 = 1")]
    [InlineData("SELECT * FROM , |")]
    [InlineData("SELECT 1 JOIN |")]
    [InlineData("SELECT * FROM dbo.Orders o WHERE o.Id = 1 JOIN |")]
    [InlineData("SELECT * FROM dbo.Orders o WHERE o.Name IS DISTINCT FROM |")]
    [InlineData("SELECT 1 AS a, |")]
    [InlineData("SELECT * FROM dbo.Orders o CROSS APPLY |")]
    [InlineData("SELECT 1 -- SELECT * FROM |")]
    [InlineData("SELECT 'SELECT * FROM |'")]
    [InlineData("/* SELECT * FROM | */")]
    [InlineData("INSERT INTO dbo.Archive SELECT * FROM |")]
    [InlineData("INSERT dbo.Archive SELECT * FROM (SELECT * FROM |) d")]
    [InlineData("SELECT 1\nINSERT dbo.Archive SELECT * FROM |")]
    [InlineData("SELECT 1\nDECLARE @value int = (SELECT MAX(Id) FROM |)")]
    [InlineData("SELECT 1\nSET @value = (SELECT MAX(Id) FROM |)")]
    [InlineData("SELECT * INTO dbo.Archive FROM |")]
    [InlineData("SELECT (SELECT MAX(Id) FROM |) INTO dbo.Archive")]
    [InlineData("UPDATE dbo.Orders SET Name = 'test' FROM |")]
    [InlineData("UPDATE dbo.Orders SET Id = (SELECT MAX(Id) FROM |)")]
    [InlineData("DELETE FROM dbo.Orders WHERE EXISTS (SELECT 1 FROM |)")]
    [InlineData("MERGE dbo.Orders USING (SELECT * FROM |) AS s ON 1 = 1 WHEN MATCHED THEN DELETE;")]
    [InlineData("CREATE VIEW dbo.v AS SELECT * FROM |")]
    [InlineData("CREATE OR ALTER PROC dbo.p AS BEGIN SELECT 1; SELECT * FROM |; END")]
    [InlineData("WITH q AS (SELECT * FROM |) INSERT dbo.Archive SELECT * FROM q")]
    [InlineData("WITH q AS (SELECT * FROM |) UPDATE q SET Id = 1")]
    [InlineData("WITH q AS (SELECT * FROM |)")]
    public void SkipsHintsWhenTheSourceOrStatementIsUnsupported(string query)
    {
        Assert.Null(Plan(query, enabled: false, defaultHints: "NOLOCK, NOWAIT"));
    }

    [Theory]
    [InlineData("WITH q AS (SELECT 1) SELECT * FROM |", "q")]
    [InlineData("WITH a AS (SELECT 1), [Q] AS (SELECT 2) SELECT * FROM |", "[q]")]
    [InlineData("WITH q AS (SELECT 1) SELECT * FROM dbo.Orders WHERE EXISTS (SELECT 1 FROM |)", "q")]
    [InlineData("WITH a AS (SELECT 1), b AS (SELECT * FROM |) SELECT * FROM b", "a")]
    [InlineData("WITH q AS (SELECT 1) SELECT * FROM q UNION ALL SELECT * FROM |", "q")]
    public void SkipsCteReferences(string query, string source)
    {
        Assert.Null(Plan(query, source, enabled: false, defaultHints: "NOLOCK"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("NOLOCK, ROWLOCK")]
    [InlineData("NOLOCK) OPTION (RECOMPILE")]
    public void BlankOrInvalidHintsDoNotPreventAnAlias(string hints)
    {
        Assert.Null(Plan("SELECT * FROM |", enabled: false, defaultHints: hints));
        Assert.Equal(new TableCompletionCommit("c"), Plan("SELECT * FROM |", defaultHints: hints));
    }

    [Fact]
    public async Task ConfiguredHintsLeaveExistingHintsInPlaceWhenAnAliasIsGenerated()
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        Assert.Equal(new TableCompletionCommit("o"), Plan("SELECT * FROM dbo.Customers c JOIN | WITH (UPDLOCK)",
            "dbo.Orders", schemaForAutoJoin: schema, defaultHints: "NOLOCK"));
    }

    [Fact]
    public void ChecksCancellationBeforeReadingTheBuffer()
    {
        Assert.Null(TableCompletion.Plan(100, (_, _) => throw new InvalidOperationException("Unexpected buffer read"),
            20, 20, "dbo.Customers", autoAlias: false, defaultHints: "NOLOCK", cancellationToken: new CancellationToken(true)));
    }

    [Fact]
    public void DisabledSettingLeavesTheExistingCommitAlone()
    {
        Assert.Null(Plan("SELECT * FROM Orders o INNER JOIN |", enabled: HelperSettings.Default.AutoTableAliases));
    }

    [Fact]
    public async Task SnippetsAndTableCompletionsLeadDirectlyToTheForeignKeyCondition()
    {
        var schema = await new SampleSchema()
            .Object(1, "dbo", "Customers").Column(1, 1, "Id", "int").PrimaryKey(1, "Id")
            .Object(2, "dbo", "CustomerAddresses").Column(2, 1, "CustomerId", "int")
            .ForeignKey(10, "FK_CustomerAddresses_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        var (from, _) = Commit(Expand("ssf") + "dbo.CustomerAddr", "[dbo].CustomerAddresses");
        var (joined, joinPlan) = Commit(Expand(from + "\nij") + "dbo.Cust", "dbo.Customers");
        Assert.Equal("SELECT * FROM [dbo].CustomerAddresses ca\nINNER JOIN dbo.Customers c", joined);
        Assert.NotNull(joinPlan.Join);
        Assert.Equal(joined.Length, joinPlan.Join.ReplaceStart);

        var join = JoinContextAnalyzer.Analyze(joined, joined.Length);
        Assert.NotNull(join);
        Assert.True(JoinPopupRules.ShouldAutoOpen(join));
        Assert.Equal(joined.Length, join.ReplaceStart);
        var suggestion = Assert.Single(JoinSuggester.Suggest(join, schema));
        Assert.Equal(JoinSuggestionKind.ForeignKey, suggestion.Kind);
        Assert.Equal(" ON c.Id = ca.CustomerId", join.Prefix + suggestion.Condition);
        Assert.Equal(PopupAction.Commit, JoinPopupRules.KeyWhileOpen(EditorKey.Return));
        Assert.Equal(PopupAction.Commit, JoinPopupRules.KeyWhileOpen(EditorKey.Tab));
    }

    [Theory]
    [InlineData("c", "o")]
    [InlineData("o", "o2")]
    public async Task OneForeignKeyIsIncludedInTheTableCompletionEdit(string customerAlias, string orderAlias)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        var query = $"SELECT * FROM dbo.Customers {customerAlias}\nJOIN ";
        var (text, plan) = Commit(query + "dbo.Or", "dbo.Orders", schema);

        Assert.Equal(query + $"dbo.Orders {orderAlias} ON {orderAlias}.CustomerId = {customerAlias}.Id", text);
        Assert.Null(plan.Join);
    }

    [Fact]
    public async Task DuplicateForeignKeysWithTheSameConditionCountOnceEvenWithNameMatches()
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int").PrimaryKey(3, "Id")
            .Column(2, 3, "RegionId", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .ForeignKey(11, "FK_Orders_Customers_Duplicate", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        var plan = Plan("SELECT * FROM dbo.Customers c CROSS JOIN dbo.Regions r JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.Equal(new TableCompletionCommit("o", JoinCondition: "o.CustomerId = c.Id"), plan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NameGuessesAndMultipleForeignKeysLeaveThePopupAvailable(bool addForeignKeys)
    {
        var sample = CustomersAndOrders();
        if (addForeignKeys)
        {
            sample.ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
                .ForeignKey(11, "FK_Orders_BillingCustomers", 2, 1, ("BillingCustomerId", "Id"));
        }

        var schema = await sample.LoadAsync();
        var plan = Plan("SELECT * FROM dbo.Customers c JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan);
        Assert.NotNull(plan.Join);
        Assert.NotEmpty(JoinSuggester.Suggest(plan.Join, schema));
        Assert.Null(plan.JoinCondition);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Customers c CROSS JOIN |")]
    [InlineData("SELECT * FROM dbo.Customers c JOIN | ON o.CustomerId = c.Id")]
    [InlineData("SELECT * FROM dbo.Customers c JOIN | WITH (NOLOCK)")]
    [InlineData("SELECT * FROM dbo.Customers c, |")]
    [InlineData("SELECT * FROM |")]
    public async Task AutomaticOnRespectsTheJoinContext(string query)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        Assert.Equal(new TableCompletionCommit("o"), Plan(query, "dbo.Orders", schemaForAutoJoin: schema));
    }

    [Theory]
    [InlineData(")", null, "")]
    [InlineData("", null, "")]
    [InlineData(") ON previous.CustomerId = c.Id", "NOLOCK", " WITH (NOLOCK)")]
    public async Task TablePickInsideJoinGroupInsertsTheLocalForeignKey(string suffix, string? hints, string expectedHints)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        const string prefix = "SELECT * FROM dbo.Orders previous LEFT JOIN (dbo.Customers c INNER JOIN ";
        const string table = "dbo.Orders";
        var sql = prefix + "dbo.ord" + suffix;
        var caret = sql.Length - suffix.Length;
        var context = CompletionContextAnalyzer.Analyze(sql, caret);
        Assert.NotNull(context);
        Assert.Equal(CompletionKind.Objects, context.Kind);
        var end = CompletionContextAnalyzer.ReplaceEnd(sql, caret, wholeName: true);
        var plan = TableCompletion.Plan(sql, context.ReplaceStart, end, table, autoAlias: true, schema, hints);

        Assert.NotNull(plan);
        Assert.Null(plan.Join);
        Assert.Null(plan.CommaEdits);
        Assert.Equal(prefix + "dbo.Orders o" + expectedHints + " ON o.CustomerId = c.Id" + suffix,
            sql[..context.ReplaceStart] + plan.Replacement(table) + sql[end..]);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Other o LEFT JOIN (dbo.Customers c JOIN |)", "o2")]
    [InlineData("SELECT * FROM (dbo.Customers c JOIN |) JOIN dbo.Other [O] ON 1 = 1", "o2")]
    [InlineData("SELECT * FROM dbo.Other o JOIN (dbo.More o2 JOIN (dbo.Customers c JOIN |))", "o3")]
    [InlineData("SELECT * FROM dbo.Other o\nGO\nSELECT * FROM (dbo.Customers c JOIN |)", "o")]
    public void JoinGroupReservesVisibleAliasesButOffersOnlyLocalOperands(string marked, string alias)
    {
        var plan = Plan(marked, "dbo.Orders", defaultHints: "NOLOCK");

        Assert.NotNull(plan?.Join);
        Assert.Equal(alias, plan.Alias);
        Assert.Equal("c", Assert.Single(plan.Join.Previous).AliasText);
        Assert.Equal(marked.IndexOf('|') + plan.Replacement("dbo.Orders").Length, plan.Join.ReplaceStart);
    }

    [Fact]
    public async Task JoinGroupKeepsAmbiguousForeignKeysForThePicker()
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .ForeignKey(11, "FK_Orders_Billing", 2, 1, ("BillingCustomerId", "Id"))
            .LoadAsync();
        var plan = Plan("SELECT * FROM dbo.Customers x JOIN (dbo.Customers c JOIN |)", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Equal("c", Assert.Single(plan.Join.Previous).AliasText);
        Assert.Equal(2, JoinSuggester.Suggest(plan.Join, schema).Count);
    }

    [Fact]
    public async Task JoinGroupCannotUseAnOuterForeignKeyOrRewriteAnOuterComma()
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan("SELECT * FROM dbo.Customers c, (dbo.Regions r JOIN |)", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Null(plan.CommaEdits);
        Assert.Equal("r", Assert.Single(plan.Join.Previous).AliasText);
        Assert.Empty(JoinSuggester.Suggest(plan.Join, schema));
    }

    [Theory]
    [InlineData("SELECT Orders.Id FROM (dbo.Customers c JOIN |)")]
    [InlineData("SELECT * FROM dbo.Other x JOIN (dbo.Customers c JOIN |) ON Orders.Id = x.Id")]
    [InlineData("SELECT * FROM (dbo.Customers c JOIN | AS old ON old.CustomerId = c.Id)")]
    [InlineData("SELECT * FROM dbo.Other x WHERE x.Id IN (1, (dbo.Customers c JOIN |))")]
    [InlineData("SELECT 1, (dbo.Customers c JOIN |)")]
    [InlineData("UPDATE dbo.Orders SET Note = 'x' FROM (dbo.Customers c JOIN |)")]
    public void JoinGroupPreservesExistingBindingsAndRejectsNonSources(string marked)
    {
        Assert.Null(Plan(marked, "dbo.Orders"));
    }

    [Theory]
    [InlineData(" ON c.Id = CustomerId)")]
    [InlineData(" WITH (UPDLOCK))")]
    [InlineData(" JOIN dbo.Items i ON i.OrderId = Id ON c.Id = CustomerId)")]
    public async Task JoinGroupPreservesExistingHintsAndConditions(string suffix)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan("SELECT * FROM (dbo.Customers c JOIN |" + suffix, "dbo.Orders", schemaForAutoJoin: schema);

        Assert.Equal(new TableCompletionCommit("o"), plan);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TablePickAboveExistingJoinOffersItsOwnCondition(bool autoInsert)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        const string query = "SELECT * FROM dbo.Customers c\nJOIN |\nLEFT JOIN dbo.Items i ON i.CustomerId = c.Id";
        var plan = Plan(query, "dbo.Orders", schemaForAutoJoin: autoInsert ? schema : null);

        Assert.NotNull(plan);
        Assert.Equal("o", plan.Alias);
        if (autoInsert)
        {
            Assert.Equal("o.CustomerId = c.Id", plan.JoinCondition);
        }
        else
        {
            Assert.NotNull(plan.Join);
            Assert.Equal("o.CustomerId = c.Id", Assert.Single(JoinSuggester.Suggest(plan.Join, schema)).Condition);
        }
    }

    [Theory]
    [InlineData("JOIN dbo.Payments p ON p.Output = OrderId ON c.Id = CustomerId")]
    [InlineData("JOIN dbo.Payments p ON p.Window = OrderId ON c.Id = CustomerId")]
    public async Task ColumnNamesInNestedConditionsCannotHideTheOuterOn(string suffix)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        var plan = Plan("SELECT * FROM dbo.Customers c LEFT JOIN |dbo.Orders| " + suffix, "dbo.Orders", schemaForAutoJoin: schema);
        Assert.Equal(new TableCompletionCommit("o"), plan);
    }

    [Theory]
    [InlineData("INNER JOIN")]
    [InlineData("INNER MERGE JOIN")]
    public async Task ReSelectingTheLeftOperandOfARightNestedJoinDoesNotAddAnOn(string innerJoin)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var query = "SELECT * FROM dbo.Customers c LEFT JOIN |dbo.Orders| " +
                    $"{innerJoin} dbo.Payments p ON p.ExternalOrderId = OrderId ON c.Id = CustomerId";

        Assert.Equal(new TableCompletionCommit("o"), Plan(query, "dbo.Orders", schemaForAutoJoin: schema));
    }

    [Fact]
    public async Task ForeignKeysToCaseDistinctAliasesRequireAPick()
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan("SELECT * FROM dbo.Customers c CROSS JOIN dbo.Customers C JOIN |",
            "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Equal(new[] { "o.CustomerId = C.Id", "o.CustomerId = c.Id" }, JoinSuggester.Suggest(plan.Join, schema).Select(s => s.Condition));
    }

    [Theory]
    [InlineData("dbo", "customers")]
    [InlineData("Dbo", "Customers")]
    public async Task CaseCollidingCatalogObjectsCannotSupplyAForeignKey(string schemaName, string tableName)
    {
        var schema = await CustomersAndOrders()
            .Object(3, schemaName, tableName).Column(3, 1, "Id", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        var plan = Plan($"SELECT * FROM {schemaName}.{tableName} c JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Empty(JoinSuggester.Suggest(plan.Join, schema));
    }

    [Fact]
    public async Task CatalogCollisionsLeaveUnrelatedVerifiedKeysForThePicker()
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Object(4, "dbo", "regions")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        var plan = Plan("SELECT * FROM dbo.Customers c JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Equal("o.CustomerId = c.Id", Assert.Single(JoinSuggester.Suggest(plan.Join, schema)).Condition);
    }

    [Fact]
    public async Task AutomaticJoinDoesNotReadColumnsForNameGuesses()
    {
        var catalog = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var columns = new EnumerationProbe<ColumnInfo>(catalog.FindTable("dbo", "Customers")!.Columns);
        var regions = new TableInfo(new TableName("dbo", "Regions"), false, columns, new[] { "Id" });
        var schema = new DatabaseSchema(catalog.Tables.Append(regions), catalog.ForeignKeys, catalog.LoadedAt);
        const string query = "SELECT * FROM dbo.Customers c CROSS JOIN dbo.Regions r JOIN |";

        var plan = Plan(query, "dbo.Orders", schemaForAutoJoin: schema);

        Assert.Equal("o.CustomerId = c.Id", plan?.JoinCondition);
        Assert.Equal(0, columns.EnumerationCount);
        JoinSuggester.Suggest(Plan(query, "dbo.Orders")!.Join!, schema);
        Assert.True(columns.EnumerationCount > 0);
    }

    [Fact]
    public async Task AutomaticJoinStopsAfterTwoDistinctConditions()
    {
        var catalog = await CustomersAndOrders()
            .Column(2, 3, "ShippingCustomerId", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .ForeignKey(11, "FK_Orders_BillingCustomers", 2, 1, ("BillingCustomerId", "Id"))
            .LoadAsync();
        var columns = new EnumerationProbe<ForeignKeyColumn>(new[] { new ForeignKeyColumn("ShippingCustomerId", "Id") });
        var third = new ForeignKeyInfo("FK_Orders_ShippingCustomers", new TableName("dbo", "Orders"), new TableName("dbo", "Customers"), columns);
        var schema = new DatabaseSchema(catalog.Tables, catalog.ForeignKeys.Append(third), catalog.LoadedAt);

        var plan = Plan("SELECT * FROM dbo.Customers c JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Equal(0, columns.EnumerationCount);
        Assert.Equal(3, JoinSuggester.Suggest(plan.Join, schema).Count);
        Assert.Equal(1, columns.EnumerationCount);
    }

    [Theory]
    [InlineData("SELECT * FROM Archive.dbo.Customers c JOIN |")]
    [InlineData("SELECT * FROM Archive..Customers c JOIN |")]
    [InlineData("SELECT * FROM Linked.Archive.dbo.Customers c JOIN |")]
    [InlineData("SELECT * FROM Customers c JOIN |")]
    [InlineData("WITH Customers AS (SELECT 1 AS OtherId) SELECT * FROM Customers c JOIN |")]
    [InlineData("USE Archive; SELECT * FROM dbo.Customers c JOIN |")]
    public async Task UnknownObjectIdentityDoesNotSupplyForeignKeys(string query)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();

        Assert.Equal(new TableCompletionCommit("o"), Plan(query, "dbo.Orders", schemaForAutoJoin: schema));
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Customers c, dbo.Regions r JOIN ", "SELECT * FROM dbo.Customers c CROSS JOIN dbo.Regions r JOIN ")]
    [InlineData("SELECT * FROM dbo.Customers c,dbo.Regions r JOIN ", "SELECT * FROM dbo.Customers c CROSS JOIN dbo.Regions r JOIN ")]
    [InlineData("SELECT * FROM dbo.Customers c,\n    dbo.Regions r JOIN ", "SELECT * FROM dbo.Customers c CROSS JOIN\n    dbo.Regions r JOIN ")]
    [InlineData("SELECT * FROM dbo.Regions r, dbo.Customers c, dbo.Regions rr JOIN ",
        "SELECT * FROM dbo.Regions r, dbo.Customers c CROSS JOIN dbo.Regions rr JOIN ")]
    [InlineData("SELECT * FROM dbo.Customers c, dbo.Regions r, dbo.Regions rr JOIN ",
        "SELECT * FROM dbo.Customers c CROSS JOIN dbo.Regions r CROSS JOIN dbo.Regions rr JOIN ")]
    public async Task OneForeignKeyAcrossCommaRewritesTheNecessarySeparators(string prefix, string rewrittenPrefix)
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var (text, plan) = Commit(prefix + "dbo.Or", "dbo.Orders", schema);

        Assert.Null(plan.Join);
        Assert.NotNull(plan.CommaEdits);
        Assert.Equal(rewrittenPrefix + "dbo.Orders o ON o.CustomerId = c.Id", RewriteCommas(text, plan.CommaEdits));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MultipleForeignKeysAcrossCommaOfferSeparateChoices(bool autoInsert)
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int").Column(2, 3, "RegionId", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .ForeignKey(11, "FK_Orders_Regions", 2, 3, ("RegionId", "Id"))
            .LoadAsync();
        const string previous = "SELECT ';';\n";
        const string prefix = previous + "SELECT * FROM dbo.Customers c, dbo.Regions r JOIN ";
        var (text, plan) = Commit(prefix + "dbo.Or", "dbo.Orders", autoInsert ? schema : null);

        Assert.Null(plan.JoinCondition);
        Assert.NotNull(plan.Join);
        Assert.Equal(prefix + "dbo.Orders o", text);
        Assert.Equal(text.Length, plan.Join.ReplaceStart);
        var suggestions = JoinSuggester.Suggest(plan.Join, schema);
        Assert.Collection(suggestions,
            local =>
            {
                Assert.Equal("o.RegionId = r.Id", local.Condition);
                Assert.Null(local.CommaEdits);
            },
            earlier =>
            {
                Assert.Equal("o.CustomerId = c.Id", earlier.Condition);
                Assert.NotNull(earlier.CommaEdits);
                Assert.Equal(previous + "SELECT * FROM dbo.Customers c CROSS JOIN dbo.Regions r JOIN dbo.Orders o ON o.CustomerId = c.Id",
                    RewriteCommas(text + plan.Join.Prefix + earlier.Condition, earlier.CommaEdits));
            });
    }

    [Fact]
    public async Task NameGuessAcrossCommaDoesNotRewriteTheQuery()
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int")
            .LoadAsync();
        var plan = Plan("SELECT * FROM dbo.Customers c, dbo.Regions r JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Empty(JoinSuggester.Suggest(plan.Join, schema));
        Assert.Null(plan.JoinCondition);
        Assert.Null(plan.CommaEdits);
    }

    [Theory]
    [InlineData("dbo.Customers", "Archive.dbo.Customers", null)]
    [InlineData("dbo.Customers", "Archive.history.Customers", null)]
    [InlineData("dbo.Customers", "Archive.dbo.Regions AS [Customers]", null)]
    [InlineData("dbo.Customers", "Archive.dbo.Customers archived", "Customers")]
    [InlineData("dbo.Customers c", "Archive.dbo.Customers", "c")]
    public async Task RewritingCommasChecksExposedNamesOfSourcesOutsideTheCachedCatalog(string source, string external, string? qualifier)
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan($"SELECT * FROM {source}, {external}, dbo.Regions r JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan);
        if (qualifier is null)
        {
            Assert.Equal(new TableCompletionCommit("o"), plan);
            return;
        }

        Assert.Null(plan.Join);
        Assert.Equal($"o.CustomerId = {qualifier}.Id", plan.JoinCondition);
        Assert.Equal(2, plan.CommaEdits!.Count);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.Customers, Archive.dbo.Customers, dbo.Regions r JOIN |")]
    [InlineData("SELECT * FROM dbo.Regions r JOIN |, Archive.dbo.Customers, dbo.Customers")]
    public async Task ExposedNameConflictDoesNotMakeAnUnrelatedForeignKeyAppearUnique(string query)
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int").Column(2, 3, "RegionId", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .ForeignKey(11, "FK_Orders_Regions", 2, 3, ("RegionId", "Id"))
            .LoadAsync();

        Assert.Equal(new TableCompletionCommit("o"), Plan(query, "dbo.Orders", schemaForAutoJoin: schema));
    }

    [Theory]
    [InlineData("SELECT * FROM Archive.dbo.Customers c, dbo.Regions r JOIN |")]
    [InlineData("SELECT * FROM dbo.Customers c, dbo.Regions r LEFT JOIN dbo.Regions rr ON r.Id = rr.Id, dbo.Regions rrr JOIN |")]
    public async Task CommaRewriteRequiresKnownObjectsAndPreservesEarlierJoinGrouping(string query)
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan(query, "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Null(plan.CommaEdits);
        Assert.Empty(JoinSuggester.Suggest(plan.Join, schema));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(" ON c.RegionId = r.Id", "o.CustomerId = c.Id")]
    public async Task APrecedingJoinNeedsItsOnBeforeItCanSupplyAnOperand(string precedingCondition, string? expected)
    {
        var schema = await CustomersAndOrders()
            .Object(3, "dbo", "Regions").Column(3, 1, "Id", "int")
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan($"SELECT * FROM dbo.Customers c LEFT JOIN dbo.Regions r{precedingCondition} INNER JOIN |",
            "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan);
        Assert.Equal(expected, plan.JoinCondition);
        Assert.Null(plan.Join);
    }

    [Theory]
    [InlineData("dbo.Regions r")]
    [InlineData("#Regions r")]
    [InlineData("@Regions r")]
    [InlineData("(SELECT 1 AS Id) r")]
    public async Task AnEarlierUnverifiedCommaSourceDoesNotPreventAnOnConditionWithinItsJoin(string earlier)
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan($"SELECT * FROM {earlier}, dbo.Customers c LEFT JOIN |", "dbo.Orders", schemaForAutoJoin: schema);

        Assert.NotNull(plan);
        Assert.Equal("o.CustomerId = c.Id", plan.JoinCondition);
        Assert.Null(plan.CommaEdits);
    }

    [Fact]
    public async Task AnUnverifiedOperandPreventsAutomaticOnEvenWithOneKnownForeignKey()
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        var plan = Plan("SELECT * FROM dbo.Customers c CROSS JOIN Archive.dbo.Customers old JOIN |", "dbo.Orders",
            schemaForAutoJoin: schema);

        Assert.NotNull(plan?.Join);
        Assert.Equal(new[] { "c", "old" }, plan.Join.Previous.Select(r => r.AliasText));
        Assert.Null(plan.JoinCondition);
        Assert.Equal("o.CustomerId = c.Id", Assert.Single(JoinSuggester.Suggest(plan.Join, schema)).Condition);
    }

    [Fact]
    public async Task AutomaticOnRequiresBothOptions()
    {
        var schema = await CustomersAndOrders()
            .ForeignKey(10, "FK_Orders_Customers", 2, 1, ("CustomerId", "Id"))
            .LoadAsync();
        const string query = "SELECT * FROM dbo.Customers c JOIN |";

        var plan = Plan(query, "dbo.Orders", schemaForAutoJoin: HelperSettings.Default.AutoInsertJoinConditions ? schema : null);
        Assert.NotNull(plan?.Join);
        Assert.Null(plan.JoinCondition);
        Assert.Null(Plan(query, "dbo.Orders", enabled: false, schemaForAutoJoin: schema));
    }

    [Fact]
    public void ReplacesTheQualifiedNameThroughTheExistingCompletionSpan()
    {
        const string text = "SELECT * FROM [old].[Order Details] WHERE 1 = 1";
        var caret = text.IndexOf("Details", StringComparison.Ordinal);
        var context = CompletionContextAnalyzer.Analyze(text, caret);
        Assert.NotNull(context);
        Assert.Equal(CompletionKind.Objects, context.Kind);
        var end = CompletionContextAnalyzer.ReplaceEnd(text, caret, wholeName: true);
        var plan = TableCompletion.Plan(text, context.ReplaceStart, end, "[new].[Customer Addresses]", autoAlias: true);
        Assert.Equal(new TableCompletionCommit("ca"), plan);
    }

    [Theory]
    [InlineData("dbo.[Order Li", "dbo.[Order Lines]", "ol")]
    [InlineData("[dbo].[Order Li", "dbo.[Order Lines]", "ol")]
    [InlineData("dbo.[Order]] Li", "dbo.[Order]] Lines]", "ol")]
    [InlineData("dbo.[Sa", "dbo.SalesOrders", "so")]
    [InlineData("[dbo].[Sa", "dbo.SalesOrders", "so")]
    public void AnUnfinishedBracketAtTheEndOfTheSourceCanCompleteWithAnAlias(string partial, string name, string alias)
    {
        const string prefix = "SELECT * FROM ";
        var (text, _) = Commit(prefix + partial, name);

        Assert.Equal(prefix + name + " " + alias, text);
    }

    [Theory]
    [InlineData("SELECT * FROM |dbo.[Order Li|nes")]
    [InlineData("SELECT * FROM |dbo.[Order Li|\n]")]
    [InlineData("SELECT * FROM |dbo.[Order]|] Lines")]
    public void DoesNotAddAnAliasWhenTheReplacementCoversOnlyPartOfAnUnfinishedBracket(string query)
    {
        Assert.Null(Plan(query, "dbo.[Order Lines]"));
    }

    [Fact]
    public void CanAddAnAliasToAnUnfinishedBracketBeforeTheFinalNewline()
    {
        Assert.Equal("ol", Plan("SELECT * FROM |dbo.[Order Li|\r\n", "dbo.[Order Lines]")?.Alias);
    }

    [Fact]
    public void RejectsAnOversizedCompletionSpanBeforeReadingIt()
    {
        Assert.Null(TableCompletion.Plan(100_000, (_, _) => throw new InvalidOperationException("Unexpected buffer read"),
            14, 100_000, "dbo.Orders", autoAlias: true, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("SELECT * FROM ", true, null, "dbo.Orders o")]
    [InlineData("SELECT * FROM ", false, "NOLOCK", "dbo.Orders WITH (NOLOCK)")]
    [InlineData("INSERT INTO ", true, null, null)]
    public void CompletionNearTheStartReadsOnlyTheRelevantStatement(string header, bool autoAlias, string? hints, string? expected)
    {
        var relevant = header + "dbo.Or;";
        var script = relevant + string.Concat(Enumerable.Repeat("\nSELECT OrderId FROM dbo.Orders;", 34_000));
        var readThrough = 0;
        var read = (int start, int count) =>
        {
            readThrough = Math.Max(readThrough, start + count);
            return script.Substring(start, count);
        };
        const string table = "dbo.Orders";
        var plan = TableCompletion.Plan(script.Length, read, header.Length, relevant.Length - 1, table, autoAlias,
            defaultHints: hints, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, plan?.Replacement(table));
        Assert.InRange(readThrough, 1, expected is null ? header.Length : 4096);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "NOLOCK")]
    public void LargeUnterminatedRelevantStatementFallsBack(bool autoAlias, string? hints)
    {
        Assert.Null(Plan("SELECT * FROM | /*" + new string('x', 70_000) + "*/ JOIN dbo.Orders c ON 1 = 1",
            enabled: autoAlias, defaultHints: hints));
    }

    private static SampleSchema CustomersAndOrders() => new SampleSchema()
        .Object(1, "dbo", "Customers").Column(1, 1, "Id", "int").PrimaryKey(1, "Id")
        .Object(2, "dbo", "Orders").Column(2, 1, "CustomerId", "int").Column(2, 2, "BillingCustomerId", "int");

    private sealed class EnumerationProbe<T>(IReadOnlyList<T> items) : IReadOnlyList<T>
    {
        public int EnumerationCount { get; private set; }
        public int Count => items.Count;
        public T this[int index] => items[index];

        public IEnumerator<T> GetEnumerator()
        {
            EnumerationCount++;
            return items.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static string RewriteCommas(string text, IReadOnlyList<JoinCommaEdit> edits)
    {
        foreach (var edit in edits.OrderByDescending(e => e.Position))
        {
            Assert.Equal(',', text[edit.Position]);
            text = text.Remove(edit.Position, 1).Insert(edit.Position, edit.Replacement);
        }

        return text;
    }

    private static TableCompletionCommit? Plan(string marked, string name = "dbo.Customers", bool enabled = true,
        DatabaseSchema? schemaForAutoJoin = null, string? defaultHints = null)
    {
        var start = marked.IndexOf('|');
        var text = marked.Remove(start, 1);
        var end = text.IndexOf('|');
        if (end < 0)
        {
            end = start;
        }
        else
        {
            text = text.Remove(end, 1);
        }

        return TableCompletion.Plan(text, start, end, name, enabled, schemaForAutoJoin, defaultHints);
    }

    private static string Expand(string text)
    {
        var expansion = new SnippetExpander(SnippetCatalog.Default).TryExpand(text, text.Length, "\n");
        Assert.NotNull(expansion);
        return text.Remove(expansion.Start, expansion.Length).Insert(expansion.Start, expansion.Text);
    }

    [Theory]
    [InlineData("dbo.", "")]
    [InlineData("dbo.SalesOrders", "")]
    [InlineData("salesor", "")]
    [InlineData("dbo.", ")d")]
    [InlineData("dbo.SalesOr", ")d")]
    [InlineData("salesor", ")d")]
    [InlineData("salesor", ")so2")]
    public void CompletesAJoinedSubqueryWithOrWithoutItsClosingParenthesis(string partial, string suffix)
    {
        const string prefix = "SELECT * FROM dbo.SalesOrders so\nJOIN (SELECT * FROM ";
        const string table = "dbo.SalesOrders";
        var text = prefix + partial + suffix;
        var caret = prefix.Length + partial.Length;
        var context = CompletionContextAnalyzer.Analyze(text, caret);
        Assert.NotNull(context);
        Assert.Equal(CompletionKind.Objects, context.Kind);
        Assert.Equal(prefix.Length, context.ReplaceStart);
        Assert.Single(CompletionMatcher.Filter(new[] { new CompletionCandidate(table, Group: 0) },
            text.Substring(context.ReplaceStart, caret - context.ReplaceStart)));

        var end = CompletionContextAnalyzer.ReplaceEnd(text, caret, wholeName: true);
        Assert.Equal(caret, end);
        var plan = TableCompletion.Plan(text, context.ReplaceStart, end, table, autoAlias: true);
        Assert.NotNull(plan);
        Assert.Equal(prefix + table + " so2" + suffix,
            text[..context.ReplaceStart] + plan.Replacement(table) + text[end..]);
    }

    private static (string Text, TableCompletionCommit Plan) Commit(string text, string name, DatabaseSchema? schemaForAutoJoin = null)
    {
        var context = CompletionContextAnalyzer.Analyze(text, text.Length);
        Assert.NotNull(context);
        Assert.Equal(CompletionKind.Objects, context.Kind);
        var plan = TableCompletion.Plan(text, context.ReplaceStart, text.Length, name, autoAlias: true, schemaForAutoJoin);
        Assert.NotNull(plan);
        return (text[..context.ReplaceStart] + plan.Replacement(name), plan);
    }
}
