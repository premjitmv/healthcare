namespace Healthcare.Workflow.Domain;

public record Input(string? Value = null, decimal Amount = 0, DateTimeOffset? When = null);
public record ClinicalEntry(string Type, string Value);
public record Advice(string Kind, string Finding, string Source, string Confidence, string Status);
public record LedgerEntry(int Attempt, decimal Billed, decimal Payment, decimal Adjustment, decimal PatientBalance);
public record EligibilityResult(bool Eligible, bool AuthorizationRequired, string X12);
public record AuthorizationResult(string Reference, string X12);
public record ClearinghouseResult(string ControlNumber, bool Accepted, string X12);
public record PayerResult(string ControlNumber, bool Denied, decimal Payment, decimal Adjustment, string? Reason, string X12);

public sealed record Journey
{
    public string? Team { get; init; }
    public string State { get; init; } = "New";
    public string? PatientAlias { get; init; }
    public DateTimeOffset? Appointment { get; init; }
    public string? Coverage { get; init; }
    public bool AuthorizationRequired { get; init; }
    public string? Authorization { get; init; }
    public ClinicalEntry[] Documentation { get; init; } = [];
    public string? Code { get; init; }
    public decimal Charge { get; init; }
    public int Attempt { get; init; }
    public string? ControlNumber { get; init; }
    public PayerResult? Settlement { get; init; }
    public string? Denial { get; init; }
    public LedgerEntry[] Ledger { get; init; } = [];
    public Advice? Advisory { get; init; }

    public bool CanRequestAdvice => Charge > 0 && Advisory?.Status != "Pending";

    public (Journey Next, string Event) Apply(string action, Input input, ClearinghouseResult? clearinghouse = null, PayerResult? payer = null,
        EligibilityResult? eligibility = null, AuthorizationResult? authorization = null, Advice? advice = null)
    {
        var value = input.Value?.Trim();
        if (value?.Length > 500)
            throw new ArgumentException("Values are limited to 500 characters.");
        return (State, action) switch
        {
            ("New", "register") when value?.StartsWith("SYN-", StringComparison.Ordinal) == true =>
                (this with { State = "Registered", PatientAlias = value }, "PatientRegistered"),
            ("Registered", "schedule") when input.When.HasValue =>
                (this with { State = "Scheduled", Appointment = input.When }, "AppointmentScheduled"),
            ("Scheduled", "coverage") when value is "SYN-STANDARD" or "SYN-AUTH" or "SYN-INACTIVE" =>
                (this with { State = "Covered", Coverage = value }, "CoverageRecorded"),
            ("Covered", "verify") when eligibility is { Eligible: false } =>
                (this with { State = "Ineligible" }, "CoverageRejected"),
            ("Covered", "verify") when eligibility is { Eligible: true } =>
                (this with { State = "Eligible", AuthorizationRequired = eligibility.AuthorizationRequired }, "CoverageVerified"),
            ("Ineligible", "coverage") when value is "SYN-STANDARD" or "SYN-AUTH" =>
                (this with { State = "Covered", Coverage = value }, "CoverageRecorded"),
            ("Eligible", "authorize") when AuthorizationRequired && authorization is not null =>
                (this with { State = "Authorized", Authorization = authorization.Reference }, "AuthorizationGranted"),
            ("Eligible", "encounter") when !AuthorizationRequired =>
                (this with { State = "InEncounter" }, "EncounterOpened"),
            ("Authorized", "encounter") => (this with { State = "InEncounter" }, "EncounterOpened"),
            ("InEncounter", "observation" or "condition" or "procedure" or "medication" or "note") when !string.IsNullOrWhiteSpace(value) && Documentation.Length < 50 =>
                (this with { Documentation = [.. Documentation, new(action, value)] }, "ClinicalEntryRecorded"),
            ("InEncounter", "complete") when Documentation.Any(entry => entry.Type == "condition") =>
                (this with { State = "EncounterCompleted" }, "EncounterCompleted"),
            ("EncounterCompleted", "code") when value is "SYN-001" or "SYN-002" =>
                (this with { State = "Coded", Code = value }, "EncounterCoded"),
            ("Coded", "charge") when input.Amount > 0 && input.Amount <= 1000000 && decimal.Round(input.Amount, 2) == input.Amount =>
                (this with { State = "Charged", Charge = input.Amount }, "ChargesCaptured"),
            ("Charged", "draft") => (this with { State = "Draft" }, "ClaimDrafted"),
            ("Draft", "validate") when Charge > 0 && Code is not null =>
                (this with { State = "Validated" }, "ClaimValidated"),
            ("Validated", "submit") =>
                (this with { State = "Submitted", Attempt = Attempt + 1, ControlNumber = null, Denial = null, Settlement = null }, "ClaimSubmitted"),
            ("Submitted", "acknowledge") when clearinghouse is not null =>
                (this with { State = clearinghouse.Accepted ? "Accepted" : "Rejected", ControlNumber = clearinghouse.ControlNumber }, "ClaimAcknowledged"),
            ("Accepted", "adjudicate") when payer is { Denied: true } =>
                (this with { State = "Denied", Denial = payer.Reason }, "ClaimDenied"),
            ("Accepted", "adjudicate") when payer is not null =>
                (this with { State = "Adjudicated", Settlement = payer }, "ClaimAdjudicated"),
            ("Denied" or "Rejected", "correct") when value is "SYN-001" or "SYN-002" =>
                (this with { State = "Draft", Code = value, Advisory = null }, "ClaimCorrected"),
            ("Denied", "appeal") when !string.IsNullOrWhiteSpace(value) =>
                (this with { State = "Appealed", Documentation = [.. Documentation, new($"appeal-{Attempt}", value)] }, "ClaimAppealed"),
            ("Appealed", "reconsider") => (this with { State = "Accepted" }, "AppealReconsidered"),
            ("Adjudicated", "remit") => (this with { State = "Remitted" }, "RemittanceReceived"),
            ("Remitted", "post") when Settlement is { Denied: false } payment && payment.Payment >= 0 && payment.Adjustment >= 0 && payment.Payment + payment.Adjustment <= Charge =>
                (this with { State = "Paid", Ledger = [.. Ledger, new(Attempt, Charge, payment.Payment, payment.Adjustment, Charge - payment.Payment - payment.Adjustment)] }, "PaymentPosted"),
            ("Paid", "reconcile") when Ledger.All(entry => entry.Billed == entry.Payment + entry.Adjustment + entry.PatientBalance) =>
                (this with { State = "Reconciled" }, "ClaimReconciled"),
            (_, "advise") when CanRequestAdvice && advice is not null =>
                (this with { Advisory = advice }, "AdviceProposed"),
            (_, "approve" or "decline") when Advisory is { Status: "Pending" } =>
                (this with { Advisory = Advisory with { Status = action == "approve" ? "Approved" : "Declined" } }, "AdviceReviewed"),
            _ => throw new InvalidOperationException($"Action '{action}' is unavailable in state '{State}' or the input is invalid.")
        };
    }
}
