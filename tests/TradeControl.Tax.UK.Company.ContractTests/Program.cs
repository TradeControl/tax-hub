using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using TradeControl.Tax.UK.Company.ContractInfrastructure;
using TradeControl.Tax.UK.Company.Projection;
using TradeControl.Tax.UK.Company.Statutory;
using TradeControl.Tax.UK.Company.Validation;
using TradeControl.Tax.UK.Company.Xbrl;
using TradeControl.Tax.UK.CompaniesHouse.Accounts.Tis6_0;
using TradeControl.Tax.UK.Hmrc.CorporationTax.Ct600.V2026;
using TradeControl.Tax.UK.Hmrc.CorporationTax.Ct600.V2026.Generated;
using TradeControl.Tax.UK.Hmrc.CorporationTax.Submission.V2026;

var assertions = 0;
var accounts = FixtureAccounts();
var validator = new CompanyContractValidator();
Assert(validator.Validate(accounts).IsValid, "Valid micro-company accounts were rejected.");

var accountsProjection = new StatutoryAccountsProjection();
var fullReport = accountsProjection.Project(accounts, false, "Example Limited accounts");
var filletedReport = accountsProjection.Project(accounts, true, "Example Limited filleted accounts");
Assert(fullReport.Facts.Count == filletedReport.Facts.Count + 12, "Filleting did not remove the current and comparative income-statement facts.");
Assert(fullReport.Facts.Any(x => x.Context.Period is XbrlPeriod.Instant p && p.Date == accounts.ComparativePeriod!.End), "Comparative instant facts are absent.");
Assert(fullReport.Facts.Any(x => x.Context.Period is XbrlPeriod.Duration p && p.Start == accounts.ComparativePeriod!.Start), "Comparative duration facts are absent.");
Assert(fullReport.Facts.Single(x => x.Concept.LocalName == "DateAuthorisationFinancialStatementsForIssue").Context.Period
        is XbrlPeriod.Instant { Date: var approvalContextDate } && approvalContextDate == accounts.Period.End,
    "The accounts-authorisation fact is not associated with the current accounting period.");
Assert(fullReport.Facts.Single(x => x.Concept.LocalName == "StartDateForPeriodCoveredByReport").Context.Period
        is XbrlPeriod.Instant { Date: var periodStartContextDate } && periodStartContextDate == accounts.Period.End,
    "The report-start fact is not associated with the current accounting period.");
Assert(accounts.IncomeStatement.Turnover.Current == 120000m, "Filleting mutated the source accounts.");
Assert(validator.Validate(fullReport).IsValid, "Full accounts XBRL facts failed validation.");
Assert(validator.Validate(filletedReport).IsValid, "Filleted accounts XBRL facts failed validation.");

var revisedAccounts = accounts with
{
    Revision = new(
        "These revised accounts replace the accounts previously filed for this period.",
        "These revised accounts are now the statutory accounts for this period.",
        "These revised accounts have been prepared as at the date of the previously filed accounts.",
        "The previously filed accounts did not comply because Corporation Tax on the profit was omitted.",
        "Corporation Tax on the profit and the resulting retained earnings have been corrected.",
        accounts.Approval.ApprovedOn)
};
Assert(validator.Validate(revisedAccounts).IsValid,
    "Valid replacement-method revised accounts were rejected.");
var revisedReport = accountsProjection.Project(revisedAccounts, true,
    "Example Limited revised accounts");
Assert(revisedReport.Facts.Count == filletedReport.Facts.Count + 7,
    "The complete FRC replacement-method revised-accounts fact set was not projected.");
var revisedIx = new IxbrlDocumentBuilder().Build(revisedReport, "revised-accounts.html");
var revisedXml = XDocument.Parse(Encoding.UTF8.GetString(revisedIx.Content));
Assert(revisedXml.Descendants(XName.Get("nonNumeric", "http://www.xbrl.org/2013/inlineXBRL")).Single(x =>
        x.Attribute("name")?.Value == "bus:ReportAnAmendedRevisedVersionPreviouslyFiledReportTruefalse").Value == "true",
    "The revised-accounts Boolean marker is absent or false.");
XNamespace revisedIxNamespace = "http://www.xbrl.org/2013/inlineXBRL";
XNamespace revisedXhtml = "http://www.w3.org/1999/xhtml";
var revisedHeader = revisedXml.Descendants(revisedIxNamespace + "header").Single();
Assert(revisedHeader.Elements().Select(x => x.Name).SequenceEqual(
        [revisedIxNamespace + "hidden", revisedIxNamespace + "references", revisedIxNamespace + "resources"])
       && revisedHeader.Element(revisedIxNamespace + "hidden")?.Elements().Single().Attribute("name")?.Value
       == "bus:ReportAnAmendedRevisedVersionPreviouslyFiledReportTruefalse",
    "The non-presentational revised-accounts Boolean marker is not retained in ix:hidden.");
var revisedStatements = revisedXml.Descendants(revisedXhtml + "div")
    .Single(element => string.Equals(element.Attribute("class")?.Value,
        "statements revised-accounts", StringComparison.Ordinal));
Assert(revisedStatements.Elements(revisedXhtml + "p").First().Value
       == "This report is a revised version of accounts previously filed.",
    "The human-readable revised-accounts marker leaks its raw Boolean value.");
Assert(revisedXml.Root!.Value.Contains("Corporation Tax on the profit was omitted", StringComparison.Ordinal)
       && revisedXml.Root.Value.Contains("resulting retained earnings have been corrected", StringComparison.Ordinal),
    "The human-readable revised-accounts replacement statements are absent.");

var ixBuilder = new IxbrlDocumentBuilder();
var fullIx = ixBuilder.Build(fullReport, "accounts.html");
var fullIxAgain = ixBuilder.Build(fullReport, "accounts.html");
var filletedIx = ixBuilder.Build(filletedReport, "accounts-filleted.html");
Assert(fullIx.Content.SequenceEqual(fullIxAgain.Content), "iXBRL serialization is not deterministic.");
Assert(fullIx.Sha256 == fullIxAgain.Sha256, "iXBRL digest is not deterministic.");
Assert(fullIx.Sha256.Length == 64, "SHA-256 digest has the wrong length.");
var ixXml = XDocument.Parse(Encoding.UTF8.GetString(fullIx.Content));
XNamespace ix = "http://www.xbrl.org/2013/inlineXBRL";
XNamespace link = "http://www.xbrl.org/2003/linkbase";
Assert(ixXml.Descendants(ix + "nonFraction").Any(), "iXBRL contains no numeric facts.");
Assert(ixXml.Descendants(ix + "nonNumeric").Any(), "iXBRL contains no non-numeric facts.");
var ixHeader = ixXml.Descendants(ix + "header").Single();
Assert(ixHeader.Parent?.Name.LocalName == "div"
    && ixHeader.Parent.Attribute("style")?.Value.Contains("display:none", StringComparison.Ordinal) == true,
    "The required ix:header is not hidden by its XHTML container.");
Assert(ixHeader.Elements().Select(x => x.Name).SequenceEqual([ix + "references", ix + "resources"]),
    "The ix:header does not contain references followed by resources.");
Assert(ixHeader.Element(ix + "references")?.Elements(link + "schemaRef").Count() == 1
    && ixHeader.Element(ix + "resources")?.Elements(link + "schemaRef").Any() == false,
    "The taxonomy schemaRef is not contained exclusively by ix:references.");
Assert(ixHeader.Element(ix + "references")?.Element(link + "schemaRef")?.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href")?.Value
    == "https://xbrl.frc.org.uk/FRS-102/2026-01-01/FRS-102-2026-01-01.xsd",
    "The FRC 2026 taxonomy entry point is not the directly retrievable HTTPS resource.");
var taxonomy = Frc2026Catalog.MicroEntity.Concepts;
Assert(taxonomy["CompanyName"].Name == new XbrlQName(Frc2026Catalog.BusinessNamespace, "EntityCurrentLegalOrRegisteredName")
    && taxonomy["CompanyNumber"].Name == new XbrlQName(Frc2026Catalog.BusinessNamespace, "UKCompaniesHouseRegisteredNumber")
    && taxonomy["PrincipalActivity"].Name == new XbrlQName(Frc2026Catalog.BusinessNamespace, "DescriptionPrincipalActivities"),
    "FRC 2026 business-identification concepts are not mapped to the business taxonomy namespace.");
Assert(taxonomy["TaxOnProfit"].Name.LocalName == "TaxTaxCreditOnProfitOrLossOnOrdinaryActivities"
    && taxonomy["ProfitLoss"].Name.LocalName == "ProfitLoss"
    && taxonomy["CreditorsWithinOneYear"].Name.LocalName == "CurrentLiabilities"
    && taxonomy["CreditorsAfterOneYear"].Name.LocalName == "Non-currentLiabilities"
    && taxonomy["CapitalAndReserves"].Name.LocalName == "Equity",
    "FRC 2026 renamed core concepts are not mapped to their published taxonomy names.");
var fixedConcepts = new HashSet<string>(StringComparer.Ordinal)
{
    "bus:AccountingStandardsApplied", "bus:AccountsStatusAuditedOrUnaudited", "bus:AccountsType",
    "bus:EntityTradingStatus", "core:DirectorSigningFinancialStatements"
};
Assert(ixXml.Descendants(ix + "nonNumeric")
        .Where(x => fixedConcepts.Contains(x.Attribute("name")?.Value ?? string.Empty))
        .All(x => x.Attribute(XNamespace.Xml + "lang") is null && string.IsNullOrEmpty(x.Value)),
    "A zero-length FRC fixedItemType fact carries text or xml:lang.");
Assert(Encoding.UTF8.GetString(fullIx.Content).Contains("120,000.00", StringComparison.Ordinal), "Displayed turnover is absent from full accounts.");
Assert(!Encoding.UTF8.GetString(filletedIx.Content).Contains("120,000.00", StringComparison.Ordinal), "Filleted accounts expose turnover.");
var filletedXml = XDocument.Parse(Encoding.UTF8.GetString(filletedIx.Content));
var filletedText = filletedXml.Root!.Value;
XNamespace xhtml = "http://www.w3.org/1999/xhtml";
XNamespace ixt = "http://www.xbrl.org/inlineXBRL/transformation/2011-07-31";
Assert(!filletedXml.Descendants().Any(element => element.Name.Namespace == xhtml
        && element.Name.LocalName is "main" or "section")
    && filletedXml.Descendants(xhtml + "style").Single().Attribute("type")?.Value == "text/css",
    "The accounts presentation uses XHTML content rejected by the Companies House gateway schema.");
Assert(filletedText.Contains("Balance sheet as at", StringComparison.Ordinal)
    && filletedText.Contains("Fixed assets", StringComparison.Ordinal)
    && filletedText.Contains("Creditors: amounts falling due within one year", StringComparison.Ordinal)
    && filletedText.Contains("Capital and reserves", StringComparison.Ordinal),
    "Filleted iXBRL is not presented as a recognisable statutory balance sheet.");
Assert(filletedText.Contains("Accounts status: Unaudited — audit exempt, no accountants' report",
           StringComparison.Ordinal)
       && filletedText.Contains("Accounts type: Filleted accounts", StringComparison.Ordinal)
       && filletedText.Contains("Accounting standard: FRS 105 micro-entities", StringComparison.Ordinal)
       && filletedText.Contains("Trading status: Trading", StringComparison.Ordinal)
       && filletedText.Contains("Dormant company: false", StringComparison.Ordinal),
    "The filing-profile classifications are not intelligible in the human-readable accounts.");
Assert(filletedXml.Descendants(ix + "nonNumeric")
        .Where(x => fixedConcepts.Contains(x.Attribute("name")?.Value ?? string.Empty))
        .All(x => x.Attribute(XNamespace.Xml + "lang") is null && string.IsNullOrEmpty(x.Value)),
    "Human-readable classifications changed the accepted fixedItemType XBRL facts.");
Assert(filletedXml.Root.GetNamespaceOfPrefix("ixt") == ixt
    && filletedXml.Descendants(xhtml + "th").Any(x => x.Value == "2026 £'s")
    && filletedXml.Descendants(xhtml + "th").Any(x => x.Value == "2025 £'s"),
    "The statutory accounts headings do not identify the sterling presentation unit.");
Assert(filletedXml.Descendants(ix + "nonFraction")
        .Where(x => x.Attribute("unitRef")?.Value is not null)
        .Any(x => x.Value == "35,000.00" && x.Attribute("format")?.Value == "ixt:numdotdecimal"),
    "Monetary facts are not displayed with accounting separators and two decimal places.");
var currentAssetsConcept = taxonomy["CurrentAssets"].Name;
var negativePresentationReport = fullReport with
{
    Facts = fullReport.Facts.Select(fact => fact.Concept == currentAssetsConcept
            && fact.Context.Period is XbrlPeriod.Instant { Date: var date }
            && date == accounts.Period.End
        ? fact with { Value = new XbrlValue.Monetary(-35000.5m) }
        : fact).ToArray()
};
var negativePresentationXml = XDocument.Parse(Encoding.UTF8.GetString(
    ixBuilder.Build(negativePresentationReport, "negative-presentation.html").Content));
var negativePresentedFact = negativePresentationXml.Descendants(ix + "nonFraction")
    .Single(x => x.Attribute("name")?.Value == "core:CurrentAssets" && x.Attribute("sign")?.Value == "-");
Assert(negativePresentedFact.Value == "35,000.50"
    && negativePresentedFact.Attribute("format")?.Value == "ixt:numdotdecimal"
    && negativePresentedFact.Parent?.Value == "(35,000.50)",
    "Negative monetary facts are not displayed in brackets while preserving the iXBRL sign.");
Assert(filletedText.Contains("Jane Director", StringComparison.Ordinal)
    && filletedText.Contains("These accounts have been prepared in accordance with the micro-entity provisions.", StringComparison.Ordinal),
    "The visible accounts omit their approval or statutory statements.");
Assert(filletedText.Contains("FRS 105 historical cost basis", StringComparison.Ordinal)
       && filletedText.Contains("Interest free and repayable on demand", StringComparison.Ordinal)
       && filletedText.Contains("Outstanding at year end", StringComparison.Ordinal),
    "The visible accounts omit the reviewed accounting policy or director-advance note.");
Assert(filletedReport.Facts.Any(x => x.Concept.LocalName == "GeneralDescriptionBasisMeasurementUsedInPreparingFinancialStatements")
       && filletedReport.Facts.Count(x => x.Concept.LocalName == "AdvancesCreditsDirectors") == 2
       && filletedReport.Facts.Any(x => x.Concept.LocalName == "AdvancesCreditsMadeInPeriodDirectors"
                                        && x.Value is XbrlValue.Monetary { Value: 10000m })
       && filletedReport.Facts.Any(x => x.Concept.LocalName == "AdvancesCreditsRepaidInPeriodDirectors"
                                        && x.Value is XbrlValue.Monetary { Value: 7000m }),
    "The reviewed accounting policy or director-advance movements are absent from the FRC 2026 fact set.");
Assert(filletedXml.Descendants(ix + "nonFraction").Count() + filletedXml.Descendants(ix + "nonNumeric").Count()
    == filletedReport.Facts.Count, "The visible statutory accounts do not render every projected fact exactly once.");
Assert(filletedReport.Facts.Any(x => x.Concept.LocalName == "StatementThatAccountsHaveBeenPreparedInAccordanceWithProvisionsSmallCompaniesRegime"),
    "TIS 6.0 micro-entity provisions statement is absent.");
Assert(filletedReport.Facts.Any(x => x.Concept.LocalName == "StatementThatCompanyEntitledToExemptionFromAuditUnderSection477CompaniesAct2006RelatingToSmallCompanies"),
    "TIS 6.0 section 477 statement is absent.");
Assert(filletedReport.Facts.Any(x => x.Concept.LocalName == "AccountsType" && x.Context.Dimensions?.Single().Member.LocalName == "FilletedAccounts"),
    "The filing accounts type dimension is absent.");
Assert(filletedReport.Facts.Any(x => x.Concept.LocalName == "EntityDormantTruefalse" && x.Value is XbrlValue.Boolean { Value: false }),
    "The mandatory non-dormant status fact is absent.");

var chFiling = new CompaniesHouseAccountsFiling(accounts, new RegistrarStatements(true, true, true), filletedIx);
var chPackage = new CompaniesHouseFilingPackage("ABC001", "UNALLOCATED", chFiling);
var chSerializer = new CompaniesHouseEnvelopeSerializer();
var chXml = chSerializer.Serialize(chPackage);
Assert(chXml.Content.SequenceEqual(chSerializer.Serialize(chPackage).Content), "Companies House envelope is not deterministic.");
var chDocument = XDocument.Parse(Encoding.UTF8.GetString(chXml.Content));
Assert(chDocument.Descendants().Any(x => x.Name.LocalName == "CompanyNumber" && x.Value == "01234567"), "Companies House company number is absent.");
Assert(chDocument.Descendants().Any(x => x.Name.LocalName == "FormSubmission" && x.Name.NamespaceName == CompaniesHouseEnvelopeSerializer.FormSubmissionNamespace),
    "Published FormSubmission body is absent.");
Assert(chDocument.Descendants().Single(x => x.Name.LocalName == "Class").Value == "Accounts"
    && chDocument.Descendants().Single(x => x.Name.LocalName == "FormIdentifier").Value == "Accounts",
    "The accounts filing does not use the observed Companies House Accounts routing pair.");
Assert(chDocument.Descendants().Any(x => x.Name.LocalName == "ContentType" && x.Value == "application/xml")
    && chDocument.Descendants().Any(x => x.Name.LocalName == "Category" && x.Value == "ACCOUNTS"),
    "Published accounts attachment metadata is absent.");
Assert(!chDocument.Descendants().Any(x => x.Name.LocalName is "CompanyAccounts" or "Delivery" or "SenderDetails" or "CompanyAuthenticationCode"),
    "The preview contains an obsolete logical body or transport-time credentials.");
var embeddedAccounts = Convert.FromBase64String(chDocument.Descendants().Single(x => x.Name.LocalName == "Data").Value);
Assert(embeddedAccounts.SequenceEqual(filletedIx.Content), "FormSubmission did not preserve the exact iXBRL bytes.");
Assert(validator.Validate(chPackage).IsValid, "Valid Companies House filing package was rejected.");
var invalidChPackage = chPackage with { Filing = chFiling with { Statements = new(false, true, true) } };
Assert(validator.Validate(invalidChPackage).Findings.Any(x => x.Code == "CH004"),
    "A missing Companies House micro-entity statement was not rejected.");
Assert(CompaniesHouseEndpointSet.SubmitAccounts.RequiresStatusPolling, "Companies House submission must expose polling semantics.");
var specificStatus = new CompaniesHouseSubmissionStatusRequest("PRESENTER01", CompaniesHouseStatusQueryScope.Submission, "ABC001");
var statusRequest = chSerializer.SerializeStatusRequest(specificStatus);
Assert(XDocument.Parse(Encoding.UTF8.GetString(statusRequest.Content)).Descendants().Any(x => x.Name.LocalName == "GetSubmissionStatus"),
    "GetSubmissionStatus request contract is absent.");
Assert(!specificStatus.RequiresStatusAcknowledgement
    && new CompaniesHouseSubmissionStatusRequest("PRESENTER01", CompaniesHouseStatusQueryScope.Presenter).RequiresStatusAcknowledgement,
    "Conditional StatusAck semantics do not distinguish specific and general polls.");
Assert(XDocument.Parse(Encoding.UTF8.GetString(chSerializer.SerializeStatusAcknowledgement().Content)).Descendants()
    .Any(x => x.Name.LocalName == "StatusAck" && !x.HasElements), "The conditional StatusAck contract is not empty.");
var statusXml = Encoding.UTF8.GetBytes("<SubmissionStatus xmlns='http://xmlgw.companieshouse.gov.uk'><Status><SubmissionNumber>ABC001</SubmissionNumber><StatusCode>REJECT</StatusCode><CompanyNumber>01234567</CompanyNumber><Rejections><Reject><RejectCode>100</RejectCode><Description>Rejected</Description></Reject></Rejections></Status></SubmissionStatus>");
Assert(chSerializer.ParseSubmissionStatuses(statusXml).Single().StatusCode == CompaniesHouseSubmissionStatusCode.Reject,
    "Published rejection status was not parsed.");

var computation = FixtureComputation(accounts.Period);
Assert(computation.AdjustedTradingProfit == 30000m, "Adjusted trading profit calculation changed.");
var ct600 = new Ct600Return(accounts.Company.CompanyName, accounts.Company.CompanyNumber, "1234567890", accounts.Period,
    120000m, 28000m, 30000m, 5700m, 5700m, true, true,
    new Ct600A(10000m, 3375m, 3375m), "Jane Director", new DateOnly(2026, 7, 31));
var computationReport = new CorporationTaxComputationProjection().Project(computation, ct600);
Assert(validator.Validate(computationReport).IsValid, "Computation XBRL facts failed validation.");
Assert(computationReport.Facts.All(fact => fact.Context.Dimensions is { Count: > 0 }),
    "A CT2025 computation fact is missing its required dimensional context.");
Assert(computationReport.Facts.Single(fact => fact.Concept.LocalName == "ProfitLossPerAccounts")
        .Context.TypedDimensions?.Single().Dimension.LocalName == "BusinessNameDimension",
    "The trade computation context is missing its CT2025 typed business-name dimension.");
var computationIx = ixBuilder.Build(computationReport, "computation.html");
Assert(computationIx.Content.Length > 0, "Computation iXBRL is empty.");
var computationDocument = XDocument.Parse(Encoding.UTF8.GetString(computationIx.Content));
XNamespace xbrldi = "http://xbrl.org/2006/xbrldi";
Assert(computationDocument.Descendants(xbrldi + "typedMember").Any(member =>
        member.Attribute("dimension")?.Value == "ctcomp:BusinessNameDimension"
        && member.Elements().Single().Name.LocalName == "BusinessNameDomain"),
    "The CT2025 typed business-name dimension was not serialized into iXBRL.");
var computationIdentityFacts = computationDocument.Descendants(ix + "nonNumeric")
    .Where(fact => fact.Attribute("name")?.Value is "ctcomp:CompanyName" or "ctcomp:TaxReference")
    .ToArray();
Assert(computationIdentityFacts.Length == 2
    && computationIdentityFacts.All(fact => fact.Attribute(XNamespace.Xml + "lang") is null),
    "The CT2025 CompanyName or TaxReference fact carries the schema-invalid xml:lang attribute.");
Assert(computationIdentityFacts.Single(fact => fact.Attribute("name")?.Value == "ctcomp:CompanyName").Value == ct600.CompanyName
    && computationIdentityFacts.Single(fact => fact.Attribute("name")?.Value == "ctcomp:TaxReference").Value == ct600.Utr,
    "Removing xml:lang changed a CT2025 identity value.");

var ctPackage = new CorporationTaxReturnPackage(ct600, computation, fullIx, computationIx, []);
Assert(validator.Validate(ctPackage).IsValid, "Valid Corporation Tax package was rejected.");
var ctSerializer = new CorporationTaxPackageSerializer();
var ctXml = ctSerializer.Serialize(ctPackage, "CT-CORR-1");
Assert(ctXml.Content.SequenceEqual(ctSerializer.Serialize(ctPackage, "CT-CORR-1").Content), "Corporation Tax serialization is not deterministic.");
var ctDocument = XDocument.Parse(Encoding.UTF8.GetString(ctXml.Content));
Assert(ctDocument.Root?.Name.LocalName == "IRenvelope", "Corporation Tax root is not IRenvelope.");
Assert(ctDocument.Root?.Name.NamespaceName == Ct600Contract.Namespace, "Corporation Tax namespace changed.");
Assert(ctDocument.Descendants().Any(x => x.Name.LocalName == "CT600A"), "CT600A is absent from the package.");
Assert(CorporationTaxEndpointSet.Submit.ContractVersion.Contains("1.994", StringComparison.Ordinal), "CT600 endpoint metadata is not pinned to RIM 1.994.");
Assert(CorporationTaxEndpointSet.Submit.Protocol == "Transaction Engine XML"
    && CorporationTaxEndpointSet.Submit.RequiresStatusPolling,
    "Corporation Tax submission must expose its Transaction Engine XML conversation semantics.");
Assert(typeof(IRenvelope).GetCustomAttributes(false).Any(), "Official generated CT600 wire family is absent.");

var serviceSerializer = new CorporationTaxServiceRootSerializer();
var serviceRoot = serviceSerializer.Serialize(ctPackage);
Assert(serviceRoot.Content.SequenceEqual(serviceSerializer.Serialize(ctPackage).Content),
    "Corporation Tax service-root serialization is not deterministic.");
Assert(serviceRoot.Sha256 == "5877EF3864D575DC3A6EEB95B8558E85E11A0074CE4CD78DE3826520494DEEBF",
    $"The reviewed CT600 service-root golden changed to {serviceRoot.Sha256}.");
Assert(fullIx.Sha256 == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fullIx.Content))
    && computationIx.Sha256 == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(computationIx.Content)),
    "Service-root serialization changed a source iXBRL artifact or its digest.");
var serviceDocument = XDocument.Parse(Encoding.UTF8.GetString(serviceRoot.Content), LoadOptions.PreserveWhitespace);
var ct = XNamespace.Get(Ct600Contract.Namespace);
Assert(serviceDocument.Root?.Name == ct + "IRenvelope", "The CT service artifact is not a RIM IRenvelope.");
var irmarks = serviceDocument.Descendants(ct + "IRmark").ToArray();
Assert(irmarks.Length == 1 && (string?)irmarks[0].Attribute("Type") == "generic"
    && string.IsNullOrEmpty(irmarks[0].Value), "The CT service root does not contain exactly one empty generic IRmark slot.");
var xbrlSubmission = serviceDocument.Descendants(ct + "XBRLsubmission").Single();
Assert(xbrlSubmission.Elements().Select(x => x.Name.LocalName).SequenceEqual(["Computation", "Accounts"]),
    "The RIM attachment order is not computation followed by accounts.");
Assert(xbrlSubmission.Descendants(ct + "InlineXBRLDocument").Count() == 2
    && xbrlSubmission.Descendants(ct + "InlineXBRLDocument").All(x => x.Elements().Single().Name.LocalName == "html"),
    "The RIM service root does not embed both source XHTML document trees.");
Assert(!serviceRoot.Content.SequenceEqual(ctXml.Content)
    && ctDocument.Descendants(ct + "Accounts").Single().Elements().Count() == 0,
    "The old diagnostic serializer was incorrectly promoted as the service artifact.");

var fractionalComputation = computation with
{
    AccountsProfitLossBeforeTax = 211494.79428m,
    AddBacks = [],
    Deductions = [],
    CapitalAllowances = new CapitalAllowanceSchedule(0m, 0m, 0m),
    TaxableTotalProfits = 211494.79428m,
    CorporationTaxChargeable = 40184.01091m,
    TaxPayable = 40184.01091m
};
var fractionalReturn = ct600 with
{
    TaxableTotalProfits = fractionalComputation.TaxableTotalProfits,
    CorporationTaxChargeable = fractionalComputation.CorporationTaxChargeable,
    TaxPayable = fractionalComputation.TaxPayable
};
var fractionalServiceDocument = XDocument.Parse(Encoding.UTF8.GetString(serviceSerializer.Serialize(
    new CorporationTaxReturnPackage(fractionalReturn, fractionalComputation, fullIx, computationIx, [])).Content));
var financialYearTaxes = fractionalServiceDocument.Descendants(ct + "Details")
    .Where(details => details.Parent?.Name == ct + "FinancialYearOne"
        || details.Parent?.Name == ct + "FinancialYearTwo")
    .Select(details => new
    {
        Profit = decimal.Parse(details.Element(ct + "Profit")!.Value, CultureInfo.InvariantCulture),
        Rate = decimal.Parse(details.Element(ct + "TaxRate")!.Value, CultureInfo.InvariantCulture),
        Tax = decimal.Parse(details.Element(ct + "Tax")!.Value, CultureInfo.InvariantCulture)
    }).ToArray();
Assert(financialYearTaxes.Length == 2
    && financialYearTaxes.All(year => year.Tax == year.Profit * year.Rate / 100m),
    "The CT600 financial-year tax does not reconcile to its whole-pound profit and percentage rate.");
Assert(decimal.Parse(fractionalServiceDocument.Descendants(ct + "CorporationTax").Single().Value,
           CultureInfo.InvariantCulture) == financialYearTaxes.Sum(year => year.Tax),
    "The CT600 Corporation Tax total does not equal the financial-year charges.");

var marginalRelief = 1909.09091m;
var marginalComputation = new CorporationTaxComputation(
    accounts.Period,
    110000m,
    [],
    [new TaxAdjustment("Relevant distributions", 10000m)],
    new(0m, 0m, 0m),
    new(0m, 0m, 0m, 0m),
    0m,
    100000m,
    new(10000m, 110000m, 0, 0.25m, 0.19m, 0.015m,
        50000m, 250000m, 50000m, 250000m,
        25000m, marginalRelief, 23090.90909m, 0m, "MARGINAL-RELIEF"),
    23090.90909m,
    0m,
    23090.90909m);
var marginalReturn = ct600 with
{
    ProfitBeforeTax = 110000m,
    TaxableTotalProfits = 100000m,
    CorporationTaxChargeable = 23090.90909m,
    TaxPayable = 23090.90909m,
    SupplementaryPageA = null
};
var marginalPackage = new CorporationTaxReturnPackage(
    marginalReturn, marginalComputation, fullIx, computationIx, []);
Assert(validator.Validate(marginalPackage).IsValid,
    "A reconciled D > 0 marginal-relief computation was rejected.");
var marginalService = serviceSerializer.Serialize(marginalPackage);
var marginalServiceDocument = XDocument.Parse(Encoding.UTF8.GetString(marginalService.Content));
var marginalRates = marginalServiceDocument.Descendants(ct + "Details")
    .Select(details => decimal.Parse(details.Element(ct + "TaxRate")!.Value, CultureInfo.InvariantCulture))
    .Distinct()
    .Order()
    .ToArray();
Assert(marginalRates.SequenceEqual([25m])
    && marginalServiceDocument.Descendants(ct + "ThisPeriod").Single().Value == "0"
    && decimal.Parse(marginalServiceDocument.Descendants(ct + "FrankedInvestmentIncome").Single().Value,
        CultureInfo.InvariantCulture) == 10000m
    && marginalServiceDocument.Descendants(ct + "StartingOrSmallCompaniesRate").Single().Value == "yes"
    && decimal.Parse(marginalServiceDocument.Descendants(ct + "CorporationTax").Single().Value,
        CultureInfo.InvariantCulture) == 25000m
    && decimal.Parse(marginalServiceDocument.Descendants(ct + "MarginalReliefForRingFenceTrades").Single().Value,
        CultureInfo.InvariantCulture) == 1909.09m
    && decimal.Parse(marginalServiceDocument.Descendants(ct + "NetCorporationTaxChargeable").Single().Value,
        CultureInfo.InvariantCulture) == 23090.91m,
    "The CT600 did not carry the explicit marginal-relief branch and associated-company facts.");
Assert(new CorporationTaxServiceRootValidator().Validate(marginalService.Content).IsValid,
    "The marginal-relief CT600 failed the product RIM validator.");
AssertSchemaValid(marginalService.Content,
    Path.Combine(AppContext.BaseDirectory, "Fixtures", "CorporationTax", "CT-2014-v1-994.xsd"));
var serviceValidator = new CorporationTaxServiceRootValidator();
Assert(serviceValidator.Validate(serviceRoot.Content).IsValid,
    "The genuine CT service root failed the product RIM validator.");
Assert(!serviceValidator.Validate(ctXml.Content).IsValid,
    "Relabelling diagnostic Corporation Tax XML incorrectly passed the service-root validator.");
AssertSchemaValid(serviceRoot.Content,
    Path.Combine(AppContext.BaseDirectory, "Fixtures", "CorporationTax", "CT-2014-v1-994.xsd"));

var brokenResult = validator.Validate(ctPackage with { Return = ct600 with { TaxPayable = 1m } });
Assert(!brokenResult.IsValid && brokenResult.Findings.Any(x => x.Code == "CT005"), "Tax payable mismatch was not rejected.");
var brokenComputation = computation with { TaxableTotalProfits = computation.TaxableTotalProfits + 1m };
Assert(validator.Validate(ctPackage with { Computation = brokenComputation }).Findings.Any(x => x.Code == "CT010"),
    "A computation with unreconciled taxable profits was not rejected.");
var brokenCharge = computation with { CorporationTaxChargeable = computation.CorporationTaxChargeable + 1m };
Assert(validator.Validate(ctPackage with { Computation = brokenCharge }).Findings.Any(x => x.Code == "CT012"),
    "A computation with an irreconcilable Corporation Tax charge was not rejected.");
var brokenLosses = computation with { Losses = new(100m, 20m, 10m, 200m) };
Assert(validator.Validate(ctPackage with { Computation = brokenLosses }).Findings.Any(x => x.Code == "CT009"),
    "An irreconcilable loss schedule was not rejected.");
var brokenA = ct600 with { SupplementaryPageA = new Ct600A(10000m, 0m, 0m) };
Assert(validator.Validate(ctPackage with { Return = brokenA }).Findings.Any(x => x.Code == "CT600A001"), "Unsupported CT600A values were not rejected.");
var negativeA = ct600 with { SupplementaryPageA = new Ct600A(-1m, 0m, 0m) };
Assert(validator.Validate(ctPackage with { Return = negativeA }).Findings.Any(x => x.Code == "CT600A002"),
    "Negative CT600A values were not rejected.");
var noA = ctPackage with { Return = ct600 with { SupplementaryPageA = null } };
Assert(!XDocument.Parse(Encoding.UTF8.GetString(ctSerializer.Serialize(noA, "CT-CORR-NO-A").Content))
        .Descendants().Any(x => x.Name.LocalName == "CT600A"),
    "CT600A was serialized when the supplementary page was not applicable.");

var longPeriod = new ReportingPeriod(new DateOnly(2025, 1, 1), new DateOnly(2026, 6, 30));
var allocation = CorporationTaxPeriodAllocation.Split(longPeriod);
Assert(allocation.CorporationTaxPeriods.Count == 2, "Long accounts period did not create two CT periods.");
Assert(allocation.CorporationTaxPeriods[0].End.AddDays(1) == allocation.CorporationTaxPeriods[1].Start, "Split CT periods are not contiguous.");
Assert(allocation.CorporationTaxPeriods.All(x => x.InclusiveDays <= 366), "A CT period exceeds twelve months.");

Assert(new XbrlQName("urn:test", "A") == new XbrlQName("urn:test", "A"), "QName value equality failed.");
Assert(new XbrlQName("urn:test:one", "A") != new XbrlQName("urn:test:two", "A"), "QName ignored its namespace.");
Assert(Frc2026Catalog.MicroEntity.Concepts["Turnover"].Name.NamespaceUri == Frc2026Catalog.CoreNamespace, "FRC concept namespace is not pinned.");
Assert(Frc2026Catalog.MicroEntity.Concepts["AccrualsDeferredIncome"].Name.LocalName == "AccruedLiabilitiesDeferredIncome",
    "The accruals and deferred-income balance does not use the declared FRC 2026 concept.");
Assert(CompanyContractCatalog.Sources.Count == 4, "Authoritative source provenance is incomplete.");
Assert(CompanyContractCatalog.Sources.All(x => x.Sha256.Length == 64), "A source checksum is invalid.");
Assert(CompanyContractCatalog.Ct600V1994.Version == "1.994", "CT600 provenance version changed.");
Assert(CompanyContractCatalog.HmrcComputationTaxonomy2025.Version == "1.0.0",
    "Corporation Tax computational 2025 provenance version changed.");
Assert(CompanyContractCatalog.CompaniesHouseTis60.Version == "6.0", "Companies House provenance version changed.");
Assert(CompanyContractRegistry.SelectProduction("hmrc-ct600", new DateOnly(2026, 4, 7)).Version == "1.994", "Effective-date version selection failed.");
Assert(CompanyContractRegistry.SelectForPreview("companies-house-accounts", "TIS-6.0", new DateOnly(2026, 10, 3)).Status == ContractStatus.Production,
    "The effective Companies House production contract was not selected for preview.");
Assert(CompanyContractRegistry.SelectForPreview("companies-house-accounts", "future-api", new DateOnly(2026, 9, 13), true).Status == ContractStatus.Preview,
    "Explicit future-contract preview opt-in was rejected.");
AssertUnsupported(() => CompanyContractRegistry.SelectForPreview("companies-house-accounts", "future-api", new DateOnly(2026, 9, 13)),
    "A future Companies House contract was selected without preview opt-in.");
AssertUnsupported(() => CompanyContractRegistry.SelectForPreview("companies-house-accounts", "TIS-6.0", new DateOnly(2026, 9, 24)),
    "TIS 6.0 was selected before its effective date.");
AssertUnsupported(() => CompanyContractRegistry.SelectForPreview("companies-house-accounts", "unknown", new DateOnly(2026, 9, 13), true),
    "An unregistered Companies House contract was selected.");
Assert(!CompanyContractRegistry.CompaniesHouseReplacement.SubmissionReady && CompanyContractRegistry.CompaniesHouseReplacement.Status == ContractStatus.Preview,
    "Future Companies House contract became production-selectable.");
Assert(!CompanyContractRegistry.HmrcComputationTaxonomy2025.SubmissionReady,
    "The official computation taxonomy was marked submission-ready before Phase 5.8 review.");
Assert(CompanyServiceCoverageCatalog.Services.All(x => Enum.IsDefined(x.Disposition)), "A corporate service has no coverage disposition.");

var manifestPath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "manifest.json");
Assert(File.Exists(manifestPath) && File.ReadAllText(manifestPath).Contains("CT600", StringComparison.OrdinalIgnoreCase), "Offline fixture manifest was not deployed.");
using (var safeFixture = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "CompaniesHouse", "accepted-status.xml")))
    Assert(SecureXml.Parse(safeFixture).Root?.Name.LocalName == "Status", "Offline status fixture did not parse.");
try
{
    using var hostile = new MemoryStream(Encoding.UTF8.GetBytes("<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///etc/passwd'>]><x>&e;</x>"));
    SecureXml.Parse(hostile);
    throw new InvalidOperationException("DTD input was accepted.");
}
catch (System.Xml.XmlException) { assertions++; }

try
{
    SupportedCompanyProfile.Require(false, "group accounts");
    throw new InvalidOperationException("Unsupported scenario was silently accepted.");
}
catch (UnsupportedStatutoryScenarioException ex)
{
    Assert(ex.Scenario == "group accounts", "Unsupported scenario identity was lost.");
}

Console.WriteLine($"Company contract tests passed ({assertions} assertions).\n" +
    $"Artifacts: accounts={fullIx.Sha256}, computation={computationIx.Sha256}, CH={chXml.Sha256}, " +
    $"CT-diagnostic={ctXml.Sha256}, CT-service={serviceRoot.Sha256}");

void Assert(bool condition, string message)
{
    assertions++;
    if (!condition) throw new InvalidOperationException(message);
}

void AssertUnsupported(Action action, string message)
{
    try
    {
        action();
    }
    catch (UnsupportedStatutoryScenarioException)
    {
        assertions++;
        return;
    }

    throw new InvalidOperationException(message);
}

void AssertSchemaValid(byte[] bytes, string schemaPath)
{
    var errors = new List<string>();
    var schemas = new XmlSchemaSet { XmlResolver = null };
    schemas.Add(Ct600Contract.Namespace, schemaPath);
    var settings = new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        ValidationType = ValidationType.Schema,
        Schemas = schemas
    };
    settings.ValidationEventHandler += (_, args) => errors.Add(args.Message);
    using var stream = new MemoryStream(bytes, writable: false);
    using var reader = XmlReader.Create(stream, settings);
    while (reader.Read()) { }
    Assert(errors.Count == 0, "CT600 RIM XSD validation failed: " + string.Join(" | ", errors.Take(5)));
}

static StatutoryAccounts FixtureAccounts()
{
    ComparativeAmount A(decimal current, decimal comparative) => new(current, comparative);
    return new(
        new CompanyIdentity("Example Limited", "01234567"),
        new ReportingPeriod(new DateOnly(2025, 7, 1), new DateOnly(2026, 6, 30)),
        new ReportingPeriod(new DateOnly(2024, 7, 1), new DateOnly(2025, 6, 30)),
        new AccountsProfile(ReportingFramework.Frs105, AccountsType.MicroEntity, AuditStatus.UnauditedExempt, true, true),
        new StatementOfFinancialPosition(A(12000, 10000), A(35000, 30000), A(1000, 800), A(18000, 16000),
            A(18000, 14800), A(30000, 24800), A(5000, 4000), A(0, 0), A(0, 0), A(25000, 20800), A(25000, 20800)),
        new IncomeStatement(A(120000, 100000), A(1000, 500), A(60000, 50000), A(33000, 29000), A(5700, 4085), A(22300, 17415)),
        new AccountsNotes("Software development", "FRS 105 historical cost basis", 3,
            [new DirectorAdvance("Jane Director", 2000, 10000, 7000, 5000, "Interest free and repayable on demand")], []),
        new AccountsApproval(new DateOnly(2026, 7, 31), "Jane Director"));
}

static CorporationTaxComputation FixtureComputation(ReportingPeriod period) => new(
    period, 28000m,
    [new TaxAdjustment("Depreciation", 5000m)],
    [new TaxAdjustment("Non-trading income", 1000m)],
    new CapitalAllowanceSchedule(2000m, 0m, 0m),
    new LossReliefSchedule(0m, 0m, 0m, 0m),
    0m, 30000m,
    new CorporationTaxLiabilityCalculation(
        0m, 30000m, 0, 0.25m, 0.19m, 0.015m,
        50000m, 250000m, 50000m, 250000m,
        5700m, 0m, 5700m, 0m, "SMALL-PROFITS"),
    5700m, 0m, 5700m);
