using Healthcare.Workflow.Domain;
using Xunit;

namespace Healthcare.Workflow.Tests;

public class JourneyTests
{
    [Fact]
    public void AuthorizationIsRequiredBeforeOpeningEncounter()
    {
        var journey = Registered()
            .Apply("coverage", new("SYN-AUTH")).Next
            .Apply("verify", new(), eligibility: new(true, true, "271")).Next;
        Assert.Throws<InvalidOperationException>(() => journey.Apply("encounter", new()));
        journey = journey.Apply("authorize", new(), authorization: new("SYN-AUTH-1", "278")).Next;
        Assert.Equal("InEncounter", journey.Apply("encounter", new()).Next.State);
    }

    [Fact]
    public void IneligibleCoverageCanBeReplaced()
    {
        var journey = Registered().Apply("coverage", new("SYN-INACTIVE")).Next
            .Apply("verify", new(), eligibility: new(false, false, "271")).Next;
        Assert.Equal("Ineligible", journey.State);
        Assert.Equal("Covered", journey.Apply("coverage", new("SYN-STANDARD")).Next.State);
    }

    [Fact]
    public void DiagnosisIsRequiredAndPaymentCanOnlyPostOnce()
    {
        var journey = Registered().Apply("coverage", new("SYN-STANDARD")).Next
            .Apply("verify", new(), eligibility: new(true, false, "271")).Next
            .Apply("encounter", new()).Next;
        Assert.Throws<InvalidOperationException>(() => journey.Apply("complete", new()));
        journey = journey.Apply("condition", new("Synthetic")).Next
            .Apply("complete", new()).Next.Apply("code", new("SYN-002")).Next
            .Apply("charge", new(Amount: 100)).Next.Apply("draft", new()).Next.Apply("validate", new()).Next
            .Apply("submit", new()).Next.Apply("acknowledge", new(), new("1", true, "277CA")).Next
            .Apply("adjudicate", new(), payer: new("1", true, 0, 0, "Missing documentation", "835")).Next;
        Assert.Empty(journey.Ledger);
        journey = journey.Apply("advise", new(), advice: new("Denial", "Review documentation.", "SYN-POL-03", "Medium", "Pending")).Next;
        Assert.Equal("Pending", journey.Advisory?.Status);
        journey = journey.Apply("approve", new()).Next;
        Assert.Equal("Approved", journey.Advisory?.Status);
        Assert.Equal("Denied", journey.State);
        journey = journey.Apply("correct", new("SYN-001")).Next.Apply("validate", new()).Next
            .Apply("submit", new()).Next.Apply("acknowledge", new(), new("2", true, "277CA")).Next
            .Apply("adjudicate", new(), payer: new("2", false, 70, 15, null, "835")).Next
            .Apply("remit", new()).Next.Apply("post", new()).Next;
        Assert.Throws<InvalidOperationException>(() => journey.Apply("post", new()));
        journey = journey.Apply("reconcile", new()).Next;
        Assert.Equal("Reconciled", journey.State);
        Assert.Equal(new LedgerEntry(2, 100, 70, 15, 15), Assert.Single(journey.Ledger));
    }

    private static Journey Registered() => new Journey().Apply("register", new("SYN-TEST")).Next
        .Apply("schedule", new(When: DateTimeOffset.UnixEpoch)).Next;
}
