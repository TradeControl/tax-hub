using System.Text.RegularExpressions;
using System.Xml.Linq;

var assertions = 0;
void Assert(bool condition, string message)
{
    assertions++;
    if (!condition) throw new InvalidOperationException(message);
}

var root = FindRoot(AppContext.BaseDirectory);
var source = Path.Combine(root, "src");
var projects = Directory.GetFiles(source, "*.csproj", SearchOption.AllDirectories);

foreach (var contract in projects.Where(path => Path.GetFileNameWithoutExtension(path).EndsWith(".Contracts", StringComparison.Ordinal)))
{
    var references = ProjectReferences(contract);
    Assert(references.Count == 0,
        $"Contract project '{Path.GetFileName(contract)}' must not reference Application, adapters, SQL or ASP.NET Core projects.");
}

var application = projects.Single(path => Path.GetFileName(path) == "TradeControl.Tax.UK.Application.csproj");
Assert(ProjectReferences(application).All(reference => reference.Contains(".Contracts", StringComparison.Ordinal)),
    "Application may reference only contract projects.");
Assert(!SourceContains(Path.GetDirectoryName(application)!,
        "Microsoft.Data.SqlClient", "System.Data.SqlClient", "Microsoft.AspNetCore"),
    "Application contains a prohibited SQL or ASP.NET Core dependency.");

var preparation = Path.Combine(Path.GetDirectoryName(application)!, "Preparation");
Assert(!SourceContains(preparation, "HttpClient", "Bearer ", "AccessToken", "ClientSecret",
        "Adapters.Submission", "Microsoft.AspNetCore"),
    "Objective 3 preparation code contains a transport, authentication or submission-adapter concern.");

var controllers = Path.Combine(source, "TradeControl.Tax.UK.WebHarness", "Controllers");
foreach (var name in new[]
{
    "VatPreparationController.cs", "CumulativePreparationController.cs", "BodylessRequestDescriptionController.cs"
})
{
    var text = File.ReadAllText(Path.Combine(controllers, name));
    Assert(!Regex.IsMatch(text, @"\b(SqlConnection|SqlCommand|Tc[A-Z][A-Za-z0-9_]*)\b")
        && !text.Contains("SaJson.Serialize", StringComparison.Ordinal)
        && !text.Contains("VatJson.Serialize", StringComparison.Ordinal)
        && !text.Contains("Adapters.Submission", StringComparison.Ordinal),
        $"Objective 3 controller '{name}' contains SQL/Tc rows, contract serialization or submission transport.");
}

var web = projects.Single(path => Path.GetFileName(path) == "TradeControl.Tax.UK.WebHarness.csproj");
Assert(ProjectReferences(web).Any(reference => reference.Contains("Adapters.Submission", StringComparison.Ordinal)),
    "The retained legacy submission dependency changed without an explicit deprecation review.");
var objectiveThreeControllers = new[]
{
    "VatPreparationController.cs", "CumulativePreparationController.cs", "BodylessRequestDescriptionController.cs"
};
Assert(objectiveThreeControllers.All(name => !File.ReadAllText(Path.Combine(controllers, name))
        .Contains("HmrcSubmissionRunner", StringComparison.Ordinal)),
    "An Objective 3 controller can invoke the retained legacy submission runner.");

var submission = projects.Single(path => Path.GetFileName(path) == "TradeControl.Tax.UK.Adapters.Submission.csproj");
Assert(ProjectReferences(submission).Count == 1
    && ProjectReferences(submission).Single().Contains(".Application", StringComparison.Ordinal),
    "The submission adapter must depend only on the Application boundary.");
var submissionDirectory = Path.GetDirectoryName(submission)!;
Assert(!SourceContains(Path.Combine(submissionDirectory, "Audit"), "HttpClient", "AuthorizationCode", "HttpRequestMessage")
    && !SourceContains(Path.Combine(submissionDirectory, "Configuration"), "HttpClient", "AuthorizationCode", "HttpRequestMessage"),
    "OAuth transport escaped the dedicated submission OAuth boundary.");
Assert(!SourceContains(Path.Combine(submissionDirectory, "OAuth"), "/organisations/vat/", "VatJson.Serialize", "Fraud-Prevention"),
    "Phase 5.2 introduced a VAT resource call, VAT body or fraud-header behaviour.");
var fraudPrevention = Path.Combine(submissionDirectory, "FraudPrevention");
Assert(!SourceContains(fraudPrevention, "Microsoft.AspNetCore", "X-Forwarded-For", "VatJson.Serialize",
        "SaJson.SerializeCanonical", "/organisations/vat/", "Authorization: Bearer"),
    "The fraud-prevention boundary trusts HTTP headers directly or contains submission/body concerns.");
var diagnosticFactoryConsumers = Directory.GetFiles(source, "*.cs", SearchOption.AllDirectories)
    .Where(path => !path.StartsWith(fraudPrevention, StringComparison.OrdinalIgnoreCase))
    .Where(path => File.ReadAllText(path).Contains("CreateFileBackedSandboxValidatorDiagnostic",
        StringComparison.Ordinal))
    .ToArray();
Assert(diagnosticFactoryConsumers.Length == 1
    && diagnosticFactoryConsumers[0].Contains("TradeControl.Tax.UK.WebHarness", StringComparison.Ordinal),
    "The relaxed sandbox-validator formatter escaped the development WebHarness diagnostic.");
var transactionEngine = Path.Combine(submissionDirectory, "TransactionEngine");
Assert(Directory.Exists(transactionEngine)
    && !SourceContains(transactionEngine, "Microsoft.AspNetCore",
        "CorporationTaxServiceRootSerializer", "CorporationTaxReturnPackage",
        "VatJson.Serialize", "SaJson.SerializeCanonical"),
    "The Transaction Engine boundary crossed into host code or introduced a second statutory serializer.");
var transactionEngineHttpConsumers = Directory.GetFiles(transactionEngine, "*.cs", SearchOption.AllDirectories)
    .Where(path => File.ReadAllText(path).Contains("HttpClient", StringComparison.Ordinal))
    .Select(Path.GetFileName).ToArray();
Assert(transactionEngineHttpConsumers.Order().SequenceEqual(
        new[] { "CorporationTaxExternalTestConversation.cs", "TransactionEngineHttpGateway.cs" }.Order())
    && new[] { ".SendAsync(", ".PostAsync(" }.All(term =>
        !File.ReadAllText(Path.Combine(transactionEngine, "CorporationTaxExternalTestConversation.cs"))
            .Contains(term, StringComparison.Ordinal)),
    "Transaction Engine HTTP escaped its one-attempt Phase 5.10 transport boundary.");
var webHarness = Path.Combine(source, "TradeControl.Tax.UK.WebHarness");
Assert(!SourceContains(webHarness, "TransactionEngineConversationCoordinator", "TransactionEngineExchangeCoordinator",
        "HttpTransactionEngine",
        "CorporationTaxOfficialTestSubmission")
    && SourceContains(webHarness, "CorporationTaxOfficialTestPreflight",
        "CT-ETS-EXTERNAL-SEND-DISABLED", "OfficialTestExchangeEnabled"),
    "The CT-C WebHarness boundary bypasses the adapter facade or lacks an explicit exchange gate.");
var corporationTaxGateway = File.ReadAllText(Path.Combine(Path.GetDirectoryName(application)!,
    "Preparation", "CorporationTaxSubmission.cs"));
Assert(corporationTaxGateway.Contains(
        "No Corporation Tax service artifact is approved for authority dispatch.",
        StringComparison.Ordinal),
    "Phase 5.9 relaxed the fail-closed Corporation Tax submission gate.");
var businessTaxReader = File.ReadAllText(Path.Combine(source,
    "TradeControl.Tax.UK.Adapters.TradeControl", "Readers", "TcBusinessTaxReader.cs"));
Assert(!businessTaxReader.Contains(
           "var rowVersion = Convert.ToHexString((byte[])reader[\"SnapshotRowVer\"]);",
           StringComparison.Ordinal)
       && businessTaxReader.Contains(
           "Versions = [new(\"Cash.fnTaxBizComputation\", projectionToken, null)]",
           StringComparison.Ordinal),
    "Corporation Tax computation currentness still depends on database-wide @@DBTS evidence.");

var simulator = projects.Single(path => Path.GetFileName(path) == "TradeControl.Tax.UK.Tools.CompaniesHouseSimulator.csproj");
Assert(ProjectReferences(simulator).Count == 1
    && ProjectReferences(simulator).Single().Contains("Company.Contracts", StringComparison.Ordinal),
    "The Companies House simulator must depend only on the published company contracts.");
var simulatorDirectory = Path.GetDirectoryName(simulator)!;
Assert(!SourceContains(simulatorDirectory, "HttpClient", "Microsoft.AspNetCore", "TcpClient", "Socket("),
    "Block A of the Companies House simulator contains a network or host dependency.");
var simulatorConsumers = projects.Where(project => project != simulator
        && ProjectReferences(project).Any(reference =>
            reference.Contains("CompaniesHouseSimulator", StringComparison.Ordinal)))
    .Select(Path.GetFileNameWithoutExtension).OrderBy(name => name, StringComparer.Ordinal).ToArray();
Assert(simulatorConsumers.SequenceEqual(["TradeControl.Tax.UK.WebHarness"]),
    "Only the development WebHarness may reference the Companies House simulator from production-source projects.");
var webHarnessProgram = File.ReadAllText(Path.Combine(root, "src", "TradeControl.Tax.UK.WebHarness", "Program.cs"));
Assert(webHarnessProgram.Contains("builder.Environment.IsDevelopment()", StringComparison.Ordinal)
    && webHarnessProgram.Contains("DisabledCompaniesHouseSimulationDiagnostics", StringComparison.Ordinal),
    "The WebHarness simulator composition is not fail-closed outside Development.");
Assert(webHarnessProgram.Contains("/swagger-fraud.js?v=", StringComparison.Ordinal),
    "The injected Swagger diagnostic script is not cache-busted after authentication behavior changes.");
var swaggerFraudScript = File.ReadAllText(Path.Combine(root, "src", "TradeControl.Tax.UK.WebHarness",
    "wwwroot", "swagger-fraud.js"));
Assert(swaggerFraudScript.Contains(
        "nativeFetch(\"/diagnostics/hmrc/fraud-prevention/browser-session\"", StringComparison.Ordinal)
    && !swaggerFraudScript.Contains(
        "const response = await fetch(\"/diagnostics/hmrc/fraud-prevention/browser-session\"",
        StringComparison.Ordinal),
    "Background Swagger browser-fact capture can force host authentication for unrelated diagnostics.");

var companiesHouseDdl = File.ReadAllText(Path.Combine(source, "Database", "Tax",
    "CompaniesHouseWorkflow.sql"));
Assert(companiesHouseDdl.Contains("PRIMARY KEY (TenantReference, Reference)", StringComparison.Ordinal)
       && companiesHouseDdl.Contains("WHERE IsActive = 1", StringComparison.Ordinal)
       && companiesHouseDdl.Contains("CompaniesHouseAuthoritySequence", StringComparison.Ordinal),
    "Companies House workflow SQL lost tenant partitioning or one-active-filing enforcement.");
Assert(companiesHouseDdl.Contains("FOREIGN KEY (TenantReference, PreparationReference)",
           StringComparison.Ordinal)
       && companiesHouseDdl.Contains("FOREIGN KEY (TenantReference, ApprovalReference)",
           StringComparison.Ordinal),
    "Companies House workflow SQL no longer preserves its tenant-scoped evidence chain.");
Assert(companiesHouseDdl.Contains("UX_CompaniesHouseApproval_Preparation", StringComparison.Ordinal),
    "Companies House workflow SQL permits competing approvals for one exact preparation.");
Assert(companiesHouseDdl.Contains("CREATE ROLE TaxHubCompaniesHouseApplication", StringComparison.Ordinal)
       && companiesHouseDdl.Contains(
           "REVOKE SELECT, INSERT, UPDATE, DELETE ON SCHEMA::Tax",
            StringComparison.Ordinal)
       && companiesHouseDdl.Contains(
           "GRANT SELECT, INSERT, UPDATE ON OBJECT::Tax.CompaniesHousePreparation",
           StringComparison.Ordinal)
       && companiesHouseDdl.Contains(
           "GRANT SELECT, INSERT, UPDATE ON OBJECT::Tax.CompaniesHouseConversation",
           StringComparison.Ordinal)
       && !companiesHouseDdl.Contains(
           "GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::Tax",
           StringComparison.Ordinal)
       && companiesHouseDdl.Contains("tradecontrol_tax_workflow_runtime", StringComparison.Ordinal),
    "Companies House workflow SQL does not preserve its object-scoped application role.");
var corporationTaxReviewDdl = File.ReadAllText(Path.Combine(source, "Database", "Tax",
    "CorporationTaxReview.sql"));
Assert(corporationTaxReviewDdl.Contains("CREATE ROLE TaxHubCorporationTaxApplication",
           StringComparison.Ordinal)
       && corporationTaxReviewDdl.Contains(
           "REVOKE SELECT, INSERT, UPDATE ON OBJECT::Tax.CorporationTaxReview",
           StringComparison.Ordinal)
       && corporationTaxReviewDdl.Contains("TO TaxHubCorporationTaxApplication", StringComparison.Ordinal)
       && corporationTaxReviewDdl.Contains("TO tradecontrol_tax_workflow_runtime", StringComparison.Ordinal),
    "Corporation Tax review SQL does not support its product and hosted runtime roles.");
var corporationTaxPreparationDdl = File.ReadAllText(Path.Combine(source, "Database", "Tax",
    "CorporationTaxPreparation.sql"));
Assert(corporationTaxPreparationDdl.Contains("Tax.CorporationTaxPreparation", StringComparison.Ordinal)
       && corporationTaxPreparationDdl.Contains("PRIMARY KEY (TenantReference, Reference)",
           StringComparison.Ordinal)
       && corporationTaxPreparationDdl.Contains("ReturnDetailsSha256", StringComparison.Ordinal)
       && corporationTaxPreparationDdl.Contains("CREATE ROLE TaxHubCorporationTaxApplication",
           StringComparison.Ordinal)
       && corporationTaxPreparationDdl.Contains("TO TaxHubCorporationTaxApplication",
           StringComparison.Ordinal)
       && corporationTaxPreparationDdl.Contains("TO tradecontrol_tax_workflow_runtime",
           StringComparison.Ordinal)
       && corporationTaxPreparationDdl.Contains(
           "REVOKE SELECT, INSERT ON OBJECT::Tax.CorporationTaxPreparation",
           StringComparison.Ordinal)
       && !corporationTaxPreparationDdl.Contains("UPDATE Tax.CorporationTaxPreparation",
           StringComparison.OrdinalIgnoreCase)
       && !corporationTaxPreparationDdl.Contains("DELETE FROM Tax.CorporationTaxPreparation",
           StringComparison.OrdinalIgnoreCase),
    "Corporation Tax preparation SQL lost its append-only tenant evidence boundary.");
var corporationTaxApprovalDdl = File.ReadAllText(Path.Combine(source, "Database", "Tax",
    "CorporationTaxApproval.sql"));
Assert(corporationTaxApprovalDdl.Contains("Tax.CorporationTaxApproval", StringComparison.Ordinal)
       && corporationTaxApprovalDdl.Contains(
           "FOREIGN KEY (TenantReference, PreparationReference)", StringComparison.Ordinal)
       && corporationTaxApprovalDdl.Contains(
           "UNIQUE INDEX UX_Tax_CorporationTaxApproval_Preparation", StringComparison.Ordinal)
       && corporationTaxApprovalDdl.Contains("ApprovalSha256", StringComparison.Ordinal)
       && corporationTaxApprovalDdl.Contains("TO TaxHubCorporationTaxApplication",
           StringComparison.Ordinal)
       && corporationTaxApprovalDdl.Contains("TO tradecontrol_tax_workflow_runtime",
           StringComparison.Ordinal)
       && corporationTaxApprovalDdl.Contains(
           "REVOKE SELECT, INSERT, UPDATE, DELETE ON OBJECT::Tax.CorporationTaxApproval",
           StringComparison.Ordinal)
       && !corporationTaxApprovalDdl.Contains("UPDATE Tax.CorporationTaxApproval",
           StringComparison.OrdinalIgnoreCase)
       && !corporationTaxApprovalDdl.Contains("DELETE FROM Tax.CorporationTaxApproval",
           StringComparison.OrdinalIgnoreCase),
    "Corporation Tax approval SQL lost its immutable one-per-preparation evidence boundary.");
var corporationTaxConversationDdl = File.ReadAllText(Path.Combine(source, "Database", "Tax",
    "CorporationTaxConversation.sql"));
Assert(corporationTaxConversationDdl.Contains("Tax.CorporationTaxConversation", StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains(
           "PRIMARY KEY (TenantReference, Reference)", StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains(
           "UX_Tax_CorporationTaxConversation_LogicalSubmission", StringComparison.Ordinal)
       && !corporationTaxConversationDdl.Contains("WHERE IsComplete = 0", StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains("PollNotBeforeUtc datetime2(7) NULL",
           StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains("PayloadJson", StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains("TO TaxHubCorporationTaxApplication",
           StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains("TO tradecontrol_tax_workflow_runtime",
           StringComparison.Ordinal)
       && corporationTaxConversationDdl.Contains(
           "REVOKE SELECT, INSERT, UPDATE, DELETE ON OBJECT::Tax.CorporationTaxConversation",
           StringComparison.Ordinal)
       && !corporationTaxConversationDdl.Contains("DROP TABLE", StringComparison.OrdinalIgnoreCase)
       && !corporationTaxConversationDdl.Contains("DELETE FROM", StringComparison.OrdinalIgnoreCase),
    "Corporation Tax conversation SQL lost its tenant, one-send or least-privilege boundary.");
Assert(companiesHouseDdl.Contains("ALTER SCHEMA Tax TRANSFER", StringComparison.Ordinal)
       && companiesHouseDdl.Contains("DROP SCHEMA TaxHub", StringComparison.Ordinal),
    "Companies House workflow SQL does not preserve the reviewed TaxHub-to-Tax migration path.");
Assert(!companiesHouseDdl.Contains("DROP TABLE", StringComparison.OrdinalIgnoreCase)
       && !companiesHouseDdl.Contains("DELETE FROM", StringComparison.OrdinalIgnoreCase),
    "The additive Companies House workflow deployment script contains destructive DDL or DML.");

Console.WriteLine($"Tax Hub architecture tests passed ({assertions} assertions).");

static string FindRoot(string start)
{
    for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        if (File.Exists(Path.Combine(directory.FullName, "src", "TaxHub.slnx"))) return directory.FullName;
    throw new DirectoryNotFoundException("Could not locate the Tax Hub repository root.");
}

static IReadOnlyList<string> ProjectReferences(string project)
{
    var document = XDocument.Load(project);
    return document.Descendants().Where(element => element.Name.LocalName == "ProjectReference")
        .Select(element => (string?)element.Attribute("Include") ?? string.Empty).ToArray();
}

static bool SourceContains(string directory, params string[] terms) => Directory
    .GetFiles(directory, "*.cs", SearchOption.AllDirectories)
    .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
    .Select(File.ReadAllText)
    .Any(text => terms.Any(term => text.Contains(term, StringComparison.Ordinal)));
