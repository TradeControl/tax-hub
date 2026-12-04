using System.Globalization;
using TradeControl.Tax.UK.Adapters.TradeControl.Data;
using TradeControl.Tax.UK.Application.DataProvision;
using TradeControl.Tax.UK.Company.Statutory;

namespace TradeControl.Tax.UK.Adapters.TradeControl.Readers;

public sealed class TcCorporationTaxSourceReader : ICorporationTaxSource
{
    private const string AccountsSource = "UK-CO-ACCTS-2026";
    private const string CorporationTaxSource = "UK-CO-CT-2026";
    private const string IncorporationDateSetting = "COMPANY-INCORPORATION-DATE";
    private const string StatutoryAccountsReportingType = "STATUTORY-ACCOUNTS";
    private const string CompaniesHouseAuthority = "COMPANIES-HOUSE";
    private readonly string _connectionString;
    private readonly TcStatutoryContextReader _contextReader;
    private readonly TcBusinessTaxReader _taxReader;

    public TcCorporationTaxSourceReader(ConnectionFactory connectionFactory, string connectionString)
    {
        _connectionString = connectionString;
        _contextReader = new(connectionFactory, connectionString);
        _taxReader = new(connectionFactory);
    }

    public async Task<CorporationTaxSource> ReadAsync(
        CorporationTaxProjectionRequest request,
        CancellationToken cancellationToken = default)
    {
        var context = await _contextReader.ReadAsync(request.AsOfDate, cancellationToken);
        Require(context.Identity.BusinessTaxTypeCode == 0, "Corporation Tax requires a company Trade Control node.");

        var accountsPeriod = request.AccountsPeriod ?? context.BusinessTaxWindow;
        Require(accountsPeriod.End == request.AccountsPeriodEnd,
            "The selected accounts period does not end on the requested accounts-period end date.");
        var allocatedPeriods = Split(accountsPeriod);
        Require(request.ReviewedInput.Periods.Count == allocatedPeriods.Count,
            "Reviewed Corporation Tax inputs are required for every allocated Corporation Tax period.");

        var accountsProfile = context.Profiles.FirstOrDefault(value =>
            value.ReportingTypeCode == StatutoryAccountsReportingType
            && value.AuthorityCode == CompaniesHouseAuthority);
        var incorporationDate = context.Settings
            .Where(value => value.ProfileCode == accountsProfile?.ProfileCode
                && value.SettingCode == IncorporationDateSetting)
            .Select(value => DateOnly.TryParseExact(value.DisplayValue, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed : (DateOnly?)null)
            .SingleOrDefault();
        var useIncorporationCalculation = incorporationDate == accountsPeriod.Start;
        if (accountsPeriod.End.DayNumber - accountsPeriod.Start.DayNumber + 1 > 366
            && !useIncorporationCalculation)
            throw new InvalidOperationException(
                "A long Corporation Tax accounts period is supported only for first accounts beginning on the reviewed incorporation date.");
        var categoryVersionId = useIncorporationCalculation
            ? await _taxReader.ReadActiveCategoryVersionAsync(_connectionString, cancellationToken)
            : null;

        var versions = context.Identity.Versions.Concat(context.Profiles.Select(value => value.Version)).ToList();
        var periods = new List<CorporationTaxPeriodSource>();
        decimal openingLoss = 0m;
        foreach (var period in allocatedPeriods)
        {
            var reviewed = request.ReviewedInput.Periods.SingleOrDefault(value => value.Period == period)
                ?? throw new InvalidOperationException($"Reviewed inputs are missing for Corporation Tax period {period.Start:yyyy-MM-dd} to {period.End:yyyy-MM-dd}.");
            Validate(reviewed);

            var exclusiveEnd = period.End.AddDays(1).ToDateTime(TimeOnly.MinValue);
            var accounts = await _taxReader.ReadCumulativeAsync(_connectionString, AccountsSource,
                period.Start.ToDateTime(TimeOnly.MinValue), exclusiveEnd, cancellationToken);
            var tax = await _taxReader.ReadCumulativeAsync(_connectionString, CorporationTaxSource,
                period.Start.ToDateTime(TimeOnly.MinValue), exclusiveEnd, cancellationToken);
            var computation = useIncorporationCalculation
                ? null
                : await _taxReader.ReadCorporationTaxAsync(_connectionString,
                    period.Start.ToDateTime(TimeOnly.MinValue), exclusiveEnd, cancellationToken);
            var liability = useIncorporationCalculation
                ? await _taxReader.ReadFirstAccountsCorporationTaxLiabilityAsync(_connectionString,
                    period.Start.ToDateTime(TimeOnly.MinValue), period.End.ToDateTime(TimeOnly.MinValue),
                    categoryVersionId!, openingLoss, cancellationToken)
                : await _taxReader.ReadCorporationTaxLiabilityAsync(_connectionString,
                    period.Start.ToDateTime(TimeOnly.MinValue), period.End.ToDateTime(TimeOnly.MinValue),
                    cancellationToken);
            Require(accounts.ValidationStatus == TcTaxValidationStatus.Ready, "The accounts projection is not ready for Corporation Tax.");
            Require(tax.ValidationStatus == TcTaxValidationStatus.Ready, "The Corporation Tax projection is not ready.");
            Require(liability.RateFindingCode is null, liability.RateFindingCode
                ?? "The Corporation Tax rate parameters are not filing-ready.");
            Require(liability.ProfileFindingCode is null, liability.ProfileFindingCode
                ?? "The Corporation Tax reporting profile is not filing-ready.");
            Require(liability.KernelFindingCode is null, liability.KernelFindingCode
                ?? "The Corporation Tax liability calculation is invalid.");
            Require(liability.IsFilingReady,
                "The Corporation Tax liability is not filing-ready.");
            if (computation is not null)
                Require(liability.TaxDue == Math.Max(0m, computation.StatementTaxDue),
                    "The reviewed Corporation Tax liability does not reconcile to Cash.vwTaxBizStatement.");
            versions.AddRange(accounts.Versions);
            versions.AddRange(tax.Versions);
            if (computation is not null) versions.AddRange(computation.Versions);
            versions.AddRange(liability.Versions);

            decimal Value(TcCumulativeProjection projection, string tag) => projection.Values.Single(value =>
                value.TagCode == tag && value.SupportStatus == TcTaxSupportStatus.Supported).StatutoryAmount!.Value;
            StatutorySourceValue<decimal> Source(decimal value, IReadOnlyList<SourceVersion> evidence) =>
                new(value, StatutoryValueState.Source, "TradeControl", evidence);
            StatutorySourceValue<decimal> Reviewed(decimal value) =>
                new(value, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", []);
            StatutorySourceValue<decimal> Derived(decimal value) =>
                new(value, StatutoryValueState.Derived, "CO4-Computation", accounts.Versions.Concat(tax.Versions).ToArray());

            var turnover = Value(accounts, "IncomeStatement.Turnover");
            var depreciationExpense = useIncorporationCalculation
                ? liability.AccountingDepreciation
                : Value(tax, "AddBacks.AccountingDepreciation");
            var profitBridge = CorporationTaxProfitBridge.Create(
                turnover,
                Value(accounts, "IncomeStatement.OtherIncome"),
                Value(accounts, "IncomeStatement.CostOfSales"),
                Value(accounts, "IncomeStatement.AdministrativeExpenses"),
                depreciationExpense);
            if (computation is not null)
                Require(profitBridge.AdjustedProfitBeforeOtherTaxAdjustments == computation.NetProfit,
                    "The accounting profit and depreciation add-back do not reconcile to Cash.vwTaxBizTotalsByPeriod net profit.");
            var addBacks = new List<StatutorySourceValue<TaxAdjustmentDraft>>
            {
                new(new("Accounting depreciation", profitBridge.DepreciationAddBack), StatutoryValueState.Source, "TradeControl", tax.Versions)
            };
            addBacks.AddRange(reviewed.OtherAddBacks.Select(value =>
                new StatutorySourceValue<TaxAdjustmentDraft>(value, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", [])));
            var deductions = reviewed.Deductions.Select(value =>
                new StatutorySourceValue<TaxAdjustmentDraft>(value, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", [])).ToList();
            if (liability.RelevantDistributions != 0m)
                deductions.Insert(0, new(new("Relevant distributions", liability.RelevantDistributions),
                    StatutoryValueState.Source,
                    useIncorporationCalculation
                        ? "Cash.fnTaxCorpFirstAccountsLiabilityUKByVersion"
                        : "Cash.vwTaxCorpLiabilityUK",
                    liability.Versions));
            var adjustedProfit = profitBridge.AccountingProfitBeforeTax + addBacks.Sum(value => value.Value.Amount)
                - deductions.Sum(value => value.Value.Amount)
                - reviewed.CapitalAllowances.WritingDownAllowance
                - reviewed.CapitalAllowances.AnnualInvestmentAllowance
                - reviewed.CapitalAllowances.OtherAllowances;
            Require(reviewed.LossesUsed == liability.LossUsed,
                "The reviewed loss claim does not match the reviewed Corporation Tax liability.");
            var lossRelief = new LossReliefDraft(
                liability.OpeningLoss, liability.LossCreated, liability.LossUsed, liability.ClosingLoss);
            var taxableProfits = Math.Max(0m, adjustedProfit + reviewed.ChargeableGains - reviewed.LossesUsed);
            Require(taxableProfits == liability.TaxableTotalProfits,
                "The reviewed Corporation Tax adjustments do not reconcile to the reviewed taxable total profits.");
            Require(liability.AugmentedProfits == liability.TaxableTotalProfits + liability.RelevantDistributions,
                "The reviewed augmented profits do not reconcile to N plus D.");
            var chargeable = liability.TaxDue;
            var payable = Math.Max(0m, chargeable - reviewed.OtherReliefs);

            var liabilitySource = new CorporationTaxLiabilitySource(
                liability.JurisdictionCode,
                liability.TaxSourceCode,
                liability.ReportingProfileCode,
                liability.RelevantDistributions,
                liability.AugmentedProfits,
                liability.AssociatedCompanyCount,
                liability.MainRate,
                liability.SmallProfitsRate,
                liability.MarginalReliefFraction,
                liability.LowerLimit,
                liability.UpperLimit,
                liability.AdjustedLowerLimit,
                liability.AdjustedUpperLimit,
                liability.TaxBeforeMarginalRelief,
                liability.MarginalRelief,
                liability.CorporationTaxChargeable,
                liability.BusinessTaxAdjustment,
                liability.TaxDue,
                liability.CalculationCode,
                liability.RateFindingCode,
                liability.ProfileFindingCode,
                liability.KernelFindingCode,
                liability.IsAccrualReady,
                liability.IsFilingReady);

            periods.Add(new(period,
                Source(turnover, accounts.Versions),
                Derived(profitBridge.AccountingProfitBeforeTax),
                addBacks,
                deductions,
                new(reviewed.CapitalAllowances, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", []),
                new(lossRelief, StatutoryValueState.Source,
                    useIncorporationCalculation
                        ? "Cash.fnTaxCorpFirstAccountsLiabilityUKByVersion"
                        : "Cash.vwTaxLossesCarriedForward",
                    computation?.Versions ?? liability.Versions),
                Reviewed(reviewed.ChargeableGains),
                Derived(taxableProfits),
                new(liabilitySource, StatutoryValueState.Source,
                    useIncorporationCalculation
                        ? "Cash.fnTaxCorpFirstAccountsLiabilityUKByVersion"
                        : "Cash.vwTaxCorpLiabilityUK",
                    liability.Versions),
                Source(chargeable, liability.Versions),
                Reviewed(reviewed.OtherReliefs),
                Derived(payable),
                Source(computation is null ? 0m : Math.Abs(computation.StatementTaxPaid),
                    computation?.Versions ?? liability.Versions),
                Source(computation?.StatementBalance ?? liability.TaxDue,
                    computation?.Versions ?? liability.Versions),
                new(reviewed.LoansToParticipators, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", [])));
            openingLoss = liability.ClosingLoss;
        }

        var input = request.ReviewedInput;
        return new(
            context.Identity.SubjectCode,
            context.Identity.SubjectName,
            input.CompanyNumber ?? context.Identity.CompanyNumber ?? string.Empty,
            input.Utr,
            accountsPeriod,
            periods,
            new(
                new(input.DeclarantName, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", []),
                new(input.DeclarationDate, StatutoryValueState.ReviewedFilingInput, "SubmissionOperator", [])),
            versions.Distinct().ToArray());
    }

    private static IReadOnlyList<ReportingWindow> Split(ReportingWindow period)
        => CorporationTaxPeriodAllocation.Split(new ReportingPeriod(period.Start, period.End))
            .CorporationTaxPeriods.Select(value => new ReportingWindow(value.Start, value.End)).ToArray();

    private static void Validate(CorporationTaxPeriodReviewedInput input)
    {
        Require(input.OtherAddBacks.All(value => value.Amount >= 0m), "Corporation Tax add-backs cannot be negative.");
        Require(input.Deductions.All(value => value.Amount >= 0m), "Corporation Tax deductions cannot be negative.");
        Require(input.CapitalAllowances.WritingDownAllowance >= 0m
            && input.CapitalAllowances.AnnualInvestmentAllowance >= 0m
            && input.CapitalAllowances.OtherAllowances >= 0m, "Capital allowances cannot be negative.");
        Require(input.LossesUsed >= 0m, "Corporation Tax losses used cannot be negative.");
        Require(input.OtherReliefs >= 0m, "Corporation Tax reliefs cannot be negative.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
