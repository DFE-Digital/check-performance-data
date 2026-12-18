using System.Globalization;
using DfE.CheckPerformanceData.Application.Queue;
using DfE.CheckPerformanceData.Application.RequestSubmission;
using DfE.CheckPerformanceData.Application.RulesEngine;
using DfE.CheckPerformanceData.Application.ZendeskClient;
using DfE.CheckPerformanceData.Infrastructure.ZendeskClient;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.RulesEngineWorker.Consumers;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Worker;

/// <summary>
/// Verifies that <see cref="ZendeskConsumer"/> composes the correct Zendesk
/// ticket for each <see cref="DecisionStatus"/>. The most important contract:
/// the ticket the human reviewer sees must say what the engine decided and which
/// rule got us there, and must carry the school and pupil identifiers.
/// </summary>
public sealed class ZendeskConsumerTicketCompositionTests
{
    private readonly IQueueService _queueService = Substitute.For<IQueueService>();
    private readonly IZendeskService _zendesk = Substitute.For<IZendeskService>();
    private readonly IPortalDbContext _dbContext = Substitute.For<IPortalDbContext>();
    private readonly IZendeskTicketFieldService _ticketFieldService = Substitute.For<IZendeskTicketFieldService>();
    private readonly SchoolCheckingExerciseSettings _settings = new()
    {
        TargetViewTitle = "School Checking Exercise",
        BrandId = 1234,
        GroupId = 5678,
        ScrutinyGroupId = 9012,
    };

    private ZendeskConsumer NewConsumer() =>
        new(_queueService, _zendesk, _dbContext, _ticketFieldService, _settings);

    [Fact]
    public void Approved_ProducesTaskTicket_WithNormalPriority()
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.FromNote("always true"));

        var ticket = consumer.BuildTicket(NewMessage("Deceased"), decision).Ticket;

        Assert.Equal("task", ticket.Type);
        Assert.Equal("normal", ticket.Priority);
        Assert.Equal("solved", ticket.Status);
        Assert.Contains("Auto-Approved", ticket.Subject);
        Assert.Contains("Deceased", ticket.Subject);
        Assert.Equal(1234, ticket.BrandId);
        Assert.Equal(5678, ticket.GroupId);
    }

    [Fact]
    public void Rejected_ProducesTaskTicket_WithNormalPriority()
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoRejected, "ElectiveHomeEducation", "EHE-KS4",
            DecisionTrace.FromNote("dateOfRemoval > 2025-01-16 → true"));

        var ticket = consumer.BuildTicket(NewMessage("Elective home education"), decision).Ticket;

        Assert.Equal("task", ticket.Type);
        Assert.Equal("normal", ticket.Priority);
        Assert.Equal("solved", ticket.Status);
        Assert.Equal(5678, ticket.GroupId);
        Assert.Contains("Auto-Rejected", ticket.Subject);
        Assert.Contains("ElectiveHomeEducation", ticket.Subject);
    }

    [Fact]
    public void Scrutiny_ProducesHighPriorityQuestionTicket()
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "YearGroupChange", "YGC-DEF",
            DecisionTrace.FromNote("otherwise → true"));

        var ticket = consumer.BuildTicket(NewMessage("Year group change"), decision).Ticket;

        Assert.Equal("question", ticket.Type);
        Assert.Equal("high", ticket.Priority);
        Assert.Equal("new", ticket.Status);
        Assert.Equal(9012, ticket.GroupId);
        Assert.Contains("Requires Scrutiny", ticket.Subject);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public void Scrutiny_WithNoScrutinyGroup_GoesToTheMainGroup(long? scrutinyGroupId)
    {
        _settings.ScrutinyGroupId = scrutinyGroupId;
        var decision = new Decision(DecisionStatus.Scrutiny, "YearGroupChange", "YGC-DEF", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(NewMessage("Year group change"), decision).Ticket;

        Assert.Equal(5678, ticket.GroupId);
    }

    // A public comment from the API agent gets the agent signature, which looks like an email
    // to the school.
    [Fact]
    public void TicketText_IsAnInternalNote()
    {
        var msg = NewMessage("Deceased", Answer("Reason for removal", "Death certificate provided."));
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        Assert.False(NewConsumer().BuildTicket(msg, decision).Ticket.Comment!.Public);
    }

    [Fact]
    public void Description_IncludesOutcomeRuleAndAnswers()
    {
        var consumer = NewConsumer();
        var msg = NewMessage("Deceased", Answer("Reason for removal", "Death certificate provided."));
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.Contains("Outcome: Deceased", ticket.Comment!.Body);
        Assert.Contains("Decision: AutoApproved", ticket.Comment!.Body);
        Assert.Contains("Matched rule: DEC-1", ticket.Comment!.Body);
        Assert.Contains("Reason for removal: Death certificate provided.", ticket.Comment!.Body);
    }

    // The evaluation trace is admin-only: it is persisted on the change request and shown on
    // the admin requests page (admin/windows/{id}/requests). DeriveDecision passes an empty trace, but this pins the
    // stronger invariant — even handed a populated Decision, BuildTicket must not leak the
    // trace (or the pupil field values its leaf lines quote) into a Zendesk ticket.
    [Fact]
    public void Description_ExcludesTrace_EvenWhenTheDecisionCarriesOne()
    {
        var consumer = NewConsumer();
        var msg = NewMessage("Deceased", Answer("Reason for removal", "Death certificate provided."));
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1",
            new DecisionTrace(
            [
                new BranchTrace("DEC-1", TraceResult.True,
                [
                    new ConditionTrace(TraceOperator.Gte, "dateOfDeath", ["2026-01-01"],
                        new TraceValue(TraceValueKind.Known, "2026-03-14"), TraceResult.True),
                ]),
            ], Note: "second trace line"));

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.DoesNotContain("Trace:", ticket.Comment!.Body);
        Assert.DoesNotContain("dateOfDeath", ticket.Comment!.Body);
        Assert.DoesNotContain("2026-03-14", ticket.Comment!.Body);
        Assert.DoesNotContain("second trace line", ticket.Comment!.Body);

        // The rest of the description is unaffected.
        Assert.Contains("Matched rule: DEC-1", ticket.Comment!.Body);
        Assert.Contains("Reason for removal: Death certificate provided.", ticket.Comment!.Body);
    }

    [Fact]
    public void CustomFields_OmittedWhenIdsUnset()
    {
        var consumer = NewConsumer(); // engine custom-field IDs all 0
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Deceased"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => (string)f.Value! == "AutoApproved");
    }

    [Fact]
    public void PupilFields_AreMappedFromConfiguredFieldIds()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.SchoolUrnName).Returns(10L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CypmdName).Returns(11L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.UpnName).Returns(12L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.SurnameCypmdName).Returns(13L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ForenameCypmdName).Returns(14L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DateOfBirthCypmdName).Returns(15L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Other", "OTH-DEF", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Other"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 10 && (string)f.Value! == "123456");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 11 && (string)f.Value! == "1001");
        // UPN comes from the pupil's Upn (upper-cased), not the internal pupil Id.
        Assert.Contains(ticket.CustomFields!, f => f.Id == 12 && (string)f.Value! == "UPN1");
        // Surname/forename are upper-cased before mapping.
        Assert.Contains(ticket.CustomFields!, f => f.Id == 13 && (string)f.Value! == "SMITH");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 14 && (string)f.Value! == "BOB");
        // dd/MM/yyyy is normalised to ISO yyyy-MM-dd.
        Assert.Contains(ticket.CustomFields!, f => f.Id == 15 && (string)f.Value! == "2010-01-01");
    }

    // The Zendesk CYPMD_ID field is an integer field: Zendesk rejects the WHOLE ticket (422
    // "CYPMD ID: is invalid") when the value is not an integer. A pupil with a non-numeric id
    // (the UAT seed used "CY0045") must therefore lose that one field, not the ticket.
    [Fact]
    public void CypmdField_IsOmitted_WhenTheIdIsNotAnInteger()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CypmdName).Returns(11L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Other", "OTH-DEF", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Other", "KS4", cypmdId: "CY0045"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields!, f => f.Id == 11);
    }

    [Fact]
    public void CypmdField_IsOmitted_WhenTheIdIsEmpty()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CypmdName).Returns(11L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Other", "OTH-DEF", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Other", "KS4", cypmdId: ""), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields!, f => f.Id == 11);
    }

    [Fact]
    public void UpnField_IsUpperCased()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.UpnName).Returns(12L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Other", "OTH-DEF", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Other", "KS4", upn: "upn1"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 12 && (string)f.Value! == "UPN1");
    }

    // --- US1: message-derived fields (FR-002..006, FR-009, FR-010, FR-011) ---

    [Fact]
    public void RemoveTicket_PopulatesMessageDerivedFields()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DciRefCypmdName).Returns(20L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AgeCypmdName).Returns(21L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleYearName).Returns(22L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleMonthName).Returns(23L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.KeyStageName).Returns(24L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(25L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.CorrectionReason31Name, "pupil-died").Returns("4_31");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.ReasonForRemovalName, "pupil-died").Returns("deceased");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.KeyStageName, "KS2").Returns("ks2");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        var msg = NewMessage("Remove - pupil-died", "KS2");

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 20 && (string)f.Value! == "REF");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 21 && (string)f.Value! == "14");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 22 && (string)f.Value! == "2026");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 23 && (string)f.Value! == "6");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 24 && (string)f.Value! == "ks2");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 25 && (string)f.Value! == "31_");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == "4_31");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "deceased");
    }

    [Fact]
    public void RemoveTicket_PopulatesCorrectionReason_ForYearGroupChange()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(25L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.CorrectionReason31Name, "year-group-change").Returns("17_31");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "YearGroupChange", "YGC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - year-group-change", "KS4June"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 25 && (string)f.Value! == "31_");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == "17_31");
    }

    [Fact]
    public void RemoveTicket_PopulatesKeyStage_ForKS4JuneWindow()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.KeyStageName).Returns(24L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.KeyStageName, "KS4June").Returns("ks4");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died", "KS4June"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 24 && (string)f.Value! == "ks4");
    }

    [Theory]
    [InlineData("Merge", "21_", "merge_pupils")]
    [InlineData("Include", "11_", "inclusion")]
    public void MergeAndIncludeTickets_SetCorrectionTypeAndReasonForRemoval_ButNoCorrectionReason(
        string requestTypeCode, string correctionType, string reasonForRemoval)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(25L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage(requestTypeCode, "KS4June"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 25 && (string)f.Value! == correctionType);
        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == reasonForRemoval);
        Assert.DoesNotContain(ticket.CustomFields!, f => f.Id == 26);
    }

    // --- #781: the fields that the previous system sent ---

    [Theory]
    [InlineData("KS2")]
    [InlineData("KS4")]
    public void MergeTicket_SetsCorrectionReason21_AndTheLdsIdOfEachPupil(string windowType)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilIdName).Returns(30L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason21Name).Returns(60L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilId2Name).Returns(61L);

        var message = WithMatchedPupil(
            NewMessage("Merge", windowType, matchRef: "912345678"), matchRef: "012345678");
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 60 && (string)f.Value! == "5_21");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 30 && (string)f.Value! == "912345678");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 61 && (string)f.Value! == "012345678");
    }

    [Fact]
    public void NonMergeTicket_HasNoMergeFields()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason21Name).Returns(60L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilId2Name).Returns(61L);

        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(NewMessage("Include", "KS4June", matchRef: "912345678"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id is 60 or 61);
    }

    [Theory]
    [InlineData("higher", "12")]
    [InlineData("lower", "9")]
    public void YearGroupChange_SetsPupilYearGroup_FromTheChosenBranch(string higherLower, string expected)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.PupilYearGroupCypmdName).Returns(62L);

        // An answer from the branch that the school did not choose can stay in the answers.
        var message = NewMessage("Remove - year-group-change", "KS4June", answers:
        [
            Answer("reason", "Year group change", rawValue: "year-group-change"),
            Answer("higher-lower", higherLower),
            Answer("year-group-higher-moved-to", "12"),
            Answer("year-group-lower-moved-to", "9"),
        ]);
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 62 && (string)f.Value! == expected);
    }

    [Fact]
    public void PupilYearGroup_IsOmitted_ForOtherRemovalReasons()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.PupilYearGroupCypmdName).Returns(62L);

        var message = NewMessage("Remove - pupil-died", "KS4June", answers:
        [
            Answer("reason", "Pupil died", rawValue: "pupil-died"),
            Answer("year-group-higher-moved-to", "12"),
        ]);
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 62);
    }

    [Fact]
    public void AdditionalComments_JoinsEveryFreeTextAnswer()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdditionalCommentsCypmdName).Returns(63L);

        var message = NewMessage("Remove - dual-registered-moved", "KS4June", answers:
        [
            Answer("reason", "Moved school", rawValue: "dual-registered-moved"),
            TextArea("how-evidence-supports", "The pupil moved."),
            TextArea("additional-comments", "  "),
            TextArea("other-comments", "Letter attached."),
        ]);
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        var field = Assert.Single(ticket.CustomFields!, f => f.Id == 63);
        Assert.Equal($"The pupil moved.{Environment.NewLine}{Environment.NewLine}Letter attached.", field.Value);
    }

    [Fact]
    public void AdditionalComments_IsOmitted_WhenTheSchoolTypedNothing()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdditionalCommentsCypmdName).Returns(63L);

        var message = NewMessage("Remove - pupil-died", "KS4June", answers: [Answer("reason", "Pupil died", rawValue: "pupil-died")]);
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 63);
    }

    [Fact]
    public void PreviousSystemFields_AreOmitted_WhenTheirIdIsZero()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason21Name).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilId2Name).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.PupilYearGroupCypmdName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdditionalCommentsCypmdName).Returns(0L);

        var message = WithMatchedPupil(
            NewMessage("Merge", "KS4June", matchRef: "912345678", answers: [TextArea("how-evidence-supports", "Same pupil.")]),
            matchRef: "012345678");
        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 0);
    }

    [Fact]
    public void AddTicket_SetsCorrectionType10AndAdditionReason_ButNoCorrectionReason()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(25L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Addition", "ADD-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Add", "KS4June", age: 0), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 25 && (string)f.Value! == "10_");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "addition");
        Assert.DoesNotContain(ticket.CustomFields!, f => f.Id == 26);
    }

    [Fact]
    public void AddTicket_OmitsAge_BecauseANewPupilHasNoPupilRecord()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AgeCypmdName).Returns(21L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Addition", "ADD-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Add", "KS4June", age: 0), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 21);
    }

    [Fact]
    public void RemoveTicket_OmitsCorrectionReason_WhenRemovalReasonUnmapped_AndCreationSucceeds()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(25L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);
        // A removal reason with no mapping gets no correction-reason code (FR-014 edge case).

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Other", "OTH-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - unknown-reason"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 25 && (string)f.Value! == "31_");
        Assert.DoesNotContain(ticket.CustomFields!, f => f.Id == 26);
    }

    [Fact]
    public void MessageDerivedFields_OmittedWhenSourceAbsent_AndCreationSucceeds()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.KeyStageName).Returns(24L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(25L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        // KS4 window has no key-stage option (only ks1-ks3 confirmed) -> omitted (FR-006/FR-014).
        // A removal reason with no mapping has no correction-reason code -> omitted.

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Other", "OTH-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - unknown-reason"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 24);
        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 26);
        Assert.Contains(ticket.CustomFields!, f => f.Id == 25 && (string)f.Value! == "31_");
    }

    // --- US2: LDS matched pupil ID + DfE Establishment Number (FR-007, FR-008) ---

    [Theory]
    [InlineData("KS2")]
    [InlineData("KS4")]
    public void LdsMatchedPupilIdAndDfeEstablishmentNumber_AreMappedFromConfiguredFieldIds(string windowType)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilIdName).Returns(30L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DfeEstablishmentNumberName).Returns(31L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        var msg = NewMessage("Remove - pupil-died", windowType, laestab: "860/4070", matchRef: "912345678");

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 30 && (string)f.Value! == "912345678");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 31 && (string)f.Value! == "8604070");
    }

    [Theory]
    [InlineData("860/4070")]
    [InlineData("8604070")]
    [InlineData(" 860/4070 ")]
    public void DfeEstablishmentNumber_IsSentAsDigitsOnly(string laestab)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DfeEstablishmentNumberName).Returns(31L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died", "KS4", laestab: laestab), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 31 && (string)f.Value! == "8604070");
    }

    [Fact]
    public void DfeEstablishmentNumber_IsOmittedWhenLaestabHasNoDigits()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DfeEstablishmentNumberName).Returns(31L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died", "KS4", laestab: "/"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 31);
    }

    [Fact]
    public void LdsMatchedPupilIdAndDfeEstablishmentNumber_AreOmittedWhenAbsent()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilIdName).Returns(30L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DfeEstablishmentNumberName).Returns(31L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 30);
        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 31);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void LdsMatchedPupilId_IsOmittedWhenBlank(string matchRef)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilIdName).Returns(30L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(
            NewMessage("Remove - pupil-died", "KS4", matchRef: matchRef), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 30);
    }

    // --- US3: admission date + decision reason (FR-012, FR-013) ---

    [Fact]
    public void AdmissionDate_IsMappedFromPupilEntryDate()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdmissionDateName).Returns(40L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        var msg = NewMessage("Remove - pupil-died", "KS2", entryDate: "01/09/2024");

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        // dd/MM/yyyy from the pupil record is normalised to ISO yyyy-MM-dd.
        Assert.Contains(ticket.CustomFields!, f => f.Id == 40 && (string)f.Value! == "2024-09-01");
    }

    [Fact]
    public void AdmissionDate_IsMappedFromTheAdmissionDateAnswer_ForAnAddRequest()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdmissionDateName).Returns(40L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Addition", "ADD-1", DecisionTrace.Empty);
        // An Add request has no pupil record, so no ENTRYDAT. The school's answer is the source.
        var admission = Answer("admission-date", "01/09/2024", rawValue: "2024-09-01");
        var msg = NewMessage("Add", "KS4June", age: 0, answers: new[] { admission });

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 40 && (string)f.Value! == "2024-09-01");
    }

    [Fact]
    public void AdmissionDate_IsOmitted_WhenEntryDateAbsent()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdmissionDateName).Returns(40L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 40);
    }

    [Fact]
    public void AdmissionDate_IsOmitted_WhenEntryDateUnparseable()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdmissionDateName).Returns(40L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        // A supplier ENTRYDAT that matches no accepted format must never be sent raw to
        // Zendesk (it would 422 the whole ticket); the field is omitted instead.
        var msg = NewMessage("Remove - pupil-died", "KS2", entryDate: "01-09-2024");

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 40);
    }

    [Fact]
    public void AllCustomFields_Omitted_WhenConfiguredFieldIdIsZero()
    {
        // production.yml sets every ZendeskTicketFields__*Id to 0. A configured 0 must be
        // treated as "not configured" (FR-014); sending Id=0 to Zendesk 422s the whole ticket.
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DciRefCypmdName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AgeCypmdName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleYearName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleMonthName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.KeyStageName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionTypeName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.LdsMatchedPupilIdName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DfeEstablishmentNumberName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.AdmissionDateName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(0L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonRejectedName).Returns(0L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.CorrectionReason31Name, "pupil-died").Returns("4_31");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.ReasonForRemovalName, "pupil-died").Returns("deceased");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.KeyStageName, "KS4June").Returns("ks4");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        var msg = NewMessage("Remove - pupil-died", "KS4June", laestab: "860/4070", matchRef: "912345678", entryDate: "01/09/2024");

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 0);
    }

    [Fact]
    public void DecisionReasonApproved_IsMappedFromOutcomeKey()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonApprovedName, "Deceased").Returns("deceased_criteria_met");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 50 && (string)f.Value! == "deceased_criteria_met");
    }

    [Fact]
    public void DecisionReasonApproved_IsOmitted_WhenOutcomeUnmapped()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Other", "OTH-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - other"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 50);
    }

    [Fact]
    public void DecisionReasonApproved_IsMappedForAnyAutoApprovedOutcomeKey()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonApprovedName, "NotOnRoll").Returns("not_on_roll_criteria_met");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "NotOnRoll", "NOR-NONPOST16", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - not-on-roll"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 50 && (string)f.Value! == "not_on_roll_criteria_met");
    }

    [Fact]
    public void DecisionReasonApproved_IsOmitted_WhenDecisionNotAutoApproved()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonApprovedName, "Deceased").Returns("deceased_criteria_met");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 50);
    }

    [Fact]
    public void DecisionReasonApproved_IsOmitted_WhenAutoRejectedAndFlagDisabled()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonRejectedName).Returns(51L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonApprovedName, "Deceased").Returns("deceased_criteria_met");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonRejectedName, "Deceased").Returns("deceased_criteria_not_met");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoRejected, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 50);
        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 51);
    }

    [Fact]
    public void DecisionReasonRejected_IsMapped_WhenAutoRejectedAndFlagEnabled()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonRejectedName).Returns(51L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonApprovedName, "Deceased").Returns("deceased_criteria_met");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonRejectedName, "Deceased").Returns("deceased_criteria_not_met");
        _ticketFieldService.PopulateDecisionReasonForAutoRejected.Returns(true);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoRejected, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 51 && (string)f.Value! == "deceased_criteria_not_met");
        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 50);
    }

    [Fact]
    public void DecisionReasonRejected_IsOmitted_WhenAutoApproved()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonApprovedName).Returns(50L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.DecisionReasonRejectedName).Returns(51L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonApprovedName, "Deceased").Returns("deceased_criteria_met");
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.DecisionReasonRejectedName, "Deceased").Returns("deceased_criteria_not_met");
        _ticketFieldService.PopulateDecisionReasonForAutoRejected.Returns(true);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died"), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 50 && (string)f.Value! == "deceased_criteria_met");
        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => f.Id == 51);
    }

    // --- Feature 456: KS4 included Pincl rendered as a description line (US1 / FR-002, FR-003) ---

    [Fact]
    public void Description_IncludesPinclLine_ForKs4AddBackPupil()
    {
        var consumer = NewConsumer();
        // The ticket 90082 shape: a KS4 add-back where the engine fell back to Scrutiny.
        var msg = NewMessage("Remove - completed-ks4-elsewhere", "KS4June", pincl: 403);
        var decision = new Decision(DecisionStatus.Scrutiny, "CompletedKs4Elsewhere", "CKS4-DEF", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(msg, decision).Ticket;

        Assert.Contains($"Matched rule: CKS4-DEF{Environment.NewLine}Pincl: 403", ticket.Comment!.Body);
    }

    // Only an add-back pupil (P_INCL 403) gets the line. Other included codes do not.
    [Theory]
    [InlineData(401)]
    [InlineData(414)]
    [InlineData(421)]
    [InlineData(431)]
    [InlineData(402)]
    [InlineData(404)]
    [InlineData(0)]
    public void Description_ExcludesPinclLine_ForNonAddBackPincl(int pinclCode)
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died", "KS4", pincl: pinclCode), decision).Ticket;

        Assert.DoesNotContain("Pincl:", ticket.Comment!.Body);
    }

    [Fact]
    public void Description_ExcludesPinclLine_ForNonRemoveRequests()
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        foreach (var whatToChange in new[] { "Include", "Add - pupil-died", "Results enquiry - Incorrect grade" })
        {
            var ticket = consumer.BuildTicket(NewMessage(whatToChange, "KS4", pincl: 403), decision).Ticket;
            Assert.DoesNotContain("Pincl:", ticket.Comment!.Body);
        }
    }

    [Fact]
    public void Description_ExcludesPinclLine_ForPost16Window()
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "Deceased", "P16-DEF", DecisionTrace.Empty);

        // A Post16 pupil cannot hold a KS4 included Pincl: Post16 inclusion is ingest-stamped
        // (Post16PupilRecord.Included) and its seeded codes are 501/502/505/506, so the
        // add-back test (P_INCL 403) alone excludes Post16 - no window-type check is needed (FR-003).
        foreach (var code in new[] { 501, 0 })
        {
            var ticket = consumer.BuildTicket(NewMessage("Remove - student-died", "Post16", pincl: code), decision).Ticket;
            Assert.DoesNotContain("Pincl:", ticket.Comment!.Body);
        }
    }

    // The Pincl line is description-only (SC-003): it must never become a custom field. With the
    // engine field IDs unset (all 0, as in production.yml), the eligible add-back request renders
    // "Pincl: 403" in the description while CustomFields stays empty.
    [Fact]
    public void Description_IncludesPinclLine_WithoutAddingACustomField()
    {
        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.Scrutiny, "CompletedKs4Elsewhere", "CKS4-DEF", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - completed-ks4-elsewhere", "KS4June", pincl: 403), decision).Ticket;

        Assert.Contains("Pincl: 403", ticket.Comment!.Body);
        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => (string)f.Value! == "CompletedKs4Elsewhere");
    }

    // --- Feature 457: "Reason for removal" field for all mapped removal reasons (US1 / FR-001) ---

    [Fact]
    public void ReasonForRemovalField_IsAddBackRemoval_ForAddBackPupil()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.ReasonForRemovalName, "pupil-died").Returns("deceased");

        var consumer = NewConsumer();
        // pupil-died maps to its own value -> proves Pincl wins over the reason (FR-001).
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died", "KS4June", pincl: 403), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "add_back_removal");
        Assert.Contains("Pincl: 403", ticket.Comment!.Body);
    }

    // An included pupil that is not an add-back gets the value for the school's removal reason.
    [Theory]
    [InlineData(401)]
    [InlineData(414)]
    [InlineData(421)]
    [InlineData(431)]
    public void ReasonForRemovalField_IsValueForRemovalReason_ForIncludedPupilThatIsNotAddBack(int pinclCode)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.ReasonForRemovalName, "pupil-died").Returns("deceased");

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - pupil-died", "KS4June", pincl: pinclCode), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "deceased");
    }

    [Theory]
    [InlineData("Remove - completed-ks4-elsewhere")]
    [InlineData("Remove - not-on-roll")]
    [InlineData("Remove - other")]
    public void ReasonForRemovalField_IsAddBackRemoval_AcrossMultipleReasons(string requestTypeCode)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "YearGroupChange", "YGC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage(requestTypeCode, "KS4June", pincl: 403), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "add_back_removal");
        Assert.Contains("Pincl: 403", ticket.Comment!.Body);
    }

    [Theory]
    [InlineData(402)]
    [InlineData(404)]
    [InlineData(0)]
    public void ReasonForRemovalField_NotAddBack_ForNonIncludedPincl(int pinclCode)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "YearGroupChange", "YGC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - year-group-change", "KS4June", pincl: pinclCode), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => (string)f.Value! == "add_back_removal");
        Assert.DoesNotContain("Pincl:", ticket.Comment!.Body);
    }

    [Theory]
    [InlineData(501)]
    [InlineData(0)]
    public void ReasonForRemovalField_NotAddBack_ForPost16(int pinclCode)
    {
        // A Post16 pupil cannot hold a KS4-included Pincl: Post16 inclusion is ingest-stamped
        // (seeded codes 501/502/505/506), so the add-back test (P_INCL 403) alone excludes Post16.
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - student-died", "Post16", pincl: pinclCode), decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? new(), f => (string)f.Value! == "add_back_removal");
        Assert.DoesNotContain("Pincl:", ticket.Comment!.Body);
    }

    // --- Feature 457: "other" evidence variant (US2b / FR-004) ---

    [Theory]
    [InlineData("KS4June")]
    [InlineData("Post16")]
    public void ReasonForRemovalField_Other_WithEvidence(string windowType)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Other", "OTH-1", DecisionTrace.Empty);
        var evidence = Answer("evidence", "", files: AnEvidenceFile());

        var ticket = consumer.BuildTicket(NewMessage("Remove - other", windowType, pincl: 0, answers: new[] { evidence }), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "other_-_with_evidence");
    }

    [Theory]
    [InlineData("KS4June")]
    [InlineData("Post16")]
    public void ReasonForRemovalField_Other_EvidenceAnswerButNoFiles(string windowType)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Other", "OTH-1", DecisionTrace.Empty);
        var evidence = Answer("evidence", "", files: new List<FileRecord>());

        var ticket = consumer.BuildTicket(NewMessage("Remove - other", windowType, pincl: 0, answers: new[] { evidence }), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "other_-_evidence_not_required");
    }

    [Theory]
    [InlineData("KS4June")]
    [InlineData("Post16")]
    public void ReasonForRemovalField_Other_NoEvidenceAnswer_DefaultsWithEvidence(string windowType)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "Other", "OTH-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - other", windowType, pincl: 0), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "other_-_with_evidence");
    }

    // --- #778: add-back and "other" correction reason codes ---

    [Theory]
    [InlineData("Remove - pupil-died")]
    [InlineData("Remove - completed-ks4-elsewhere")]
    [InlineData("Remove - other")]
    public void CorrectionReason31_IsAddBackCode_ForEveryAddBackRemoval(string requestTypeCode)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.CorrectionReason31Name, "pupil-died").Returns("4_31");

        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(NewMessage(requestTypeCode, "KS4June", pincl: 403), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == "8_31");
    }

    [Fact]
    public void CorrectionReason31_IsAddBackCode_ForCompletedKs4Elsewhere()
    {
        // The reason maps to add-back removal whatever the pupil's P_INCL.
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.ReasonForRemovalName, "completed-ks4-elsewhere")
            .Returns("add_back_removal");

        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(NewMessage("Remove - completed-ks4-elsewhere", "KS4June", pincl: 0), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == "8_31");
    }

    [Theory]
    [InlineData("Post16", true, "329_31")]
    [InlineData("Post16", false, "330_31")]
    public void CorrectionReason31_ForOther_FollowsTheEvidence(string windowType, bool hasFiles, string expected)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);

        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);
        var evidence = Answer("evidence", "", files: hasFiles ? AnEvidenceFile() : new List<FileRecord>());

        var ticket = NewConsumer().BuildTicket(
            NewMessage("Remove - other", windowType, pincl: 0, answers: new[] { evidence }), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == expected);
    }

    // LDS wants the month that the exercise takes place. A request submitted after the window
    // started keeps the window's month. Egress reads both fields from the ticket.
    [Fact]
    public void CycleFields_ComeFromTheWindowStart_NotTheSubmissionDate()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleYearName).Returns(22L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleMonthName).Returns(23L);
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        var message = NewMessage("Remove - pupil-died", "KS4June");
        message = new RequestDocument
        {
            ReferenceNumber = message.ReferenceNumber, CheckingWindowId = message.CheckingWindowId,
            CheckingWindowStartDate = new DateTime(2025, 12, 1), CheckingWindowType = message.CheckingWindowType,
            ChangeRequestId = message.ChangeRequestId, RequestTypeCode = message.RequestTypeCode,
            SubmittedAt = new DateTime(2026, 1, 15, 9, 0, 0, DateTimeKind.Utc), SubmittedBy = message.SubmittedBy,
            School = message.School, Pupil = message.Pupil, Answers = message.Answers,
        };

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 22 && (string)f.Value! == "2025");
        Assert.Contains(ticket.CustomFields!, f => f.Id == 23 && (string)f.Value! == "12");
    }

    [Fact]
    public void CycleFields_AreOmitted_WhenTheMessageHasNoWindowStart()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleYearName).Returns(22L);
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CycleMonthName).Returns(23L);
        var decision = new Decision(DecisionStatus.AutoApproved, "Deceased", "DEC-1", DecisionTrace.Empty);
        var message = NewMessage("Remove - pupil-died", "KS4June");
        message = new RequestDocument
        {
            ReferenceNumber = message.ReferenceNumber, CheckingWindowId = message.CheckingWindowId,
            CheckingWindowType = message.CheckingWindowType, ChangeRequestId = message.ChangeRequestId,
            RequestTypeCode = message.RequestTypeCode, SubmittedAt = message.SubmittedAt, SubmittedBy = message.SubmittedBy,
            School = message.School, Pupil = message.Pupil, Answers = message.Answers,
        };

        var ticket = NewConsumer().BuildTicket(message, decision).Ticket;

        Assert.DoesNotContain(ticket.CustomFields ?? [], f => f.Id is 22 or 23);
    }

    // LDS spec v2.4 K11: a 16-19 not-on-roll removal takes the code of its sub-reason. Egress
    // reads the code from the ticket.
    [Theory]
    [InlineData("international-student", true, "326_31")]
    [InlineData("external-candidate", true, "328_31")]
    [InlineData("apprentice", true, "331_31")]
    [InlineData("other", true, "329_31")]
    [InlineData("other", false, "330_31")]
    public void CorrectionReason31_ForPost16NotOnRoll_FollowsTheSubReason(string subReason, bool hasFiles, string expected)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);

        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);
        var subAnswer = Answer("not-on-roll-reason", "A label", rawValue: subReason);
        var evidence = Answer("evidence", "", files: hasFiles ? AnEvidenceFile() : new List<FileRecord>());

        var ticket = NewConsumer().BuildTicket(
            NewMessage("Remove - not-on-roll", "Post16", pincl: 0, answers: new[] { subAnswer, evidence }), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == expected);
    }

    [Fact]
    public void CorrectionReason31_ForKs4NotOnRoll_IsTheSingleCode()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.CorrectionReason31Name).Returns(26L);
        _ticketFieldService.GetOptionValue(ZendeskTicketFieldConstants.CorrectionReason31Name, "not-on-roll").Returns("6_31");

        var decision = new Decision(DecisionStatus.Scrutiny, "Scrutiny", "SCR-1", DecisionTrace.Empty);

        var ticket = NewConsumer().BuildTicket(NewMessage("Remove - not-on-roll", "KS4June", pincl: 0), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 26 && (string)f.Value! == "6_31");
    }

    // --- Feature 457: Post16 "not-on-roll" sub-options (US2c / FR-003) ---

    [Theory]
    [InlineData("apprentice", "not_on_roll_apprentice")]
    [InlineData("external-candidate", "not_on_roll_external")]
    [InlineData("international-student", "not_on_roll_international_student")]
    public void ReasonForRemovalField_Post16NotOnRoll_SubOptions(string subReason, string expected)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "NotOnRoll", "NOR-1", DecisionTrace.Empty);
        var subAnswer = Answer("not-on-roll-reason", "A label", rawValue: subReason);

        var ticket = consumer.BuildTicket(
            NewMessage("Remove - not-on-roll", "Post16", pincl: 0, answers: new[] { subAnswer }),
            decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == expected);
    }

    [Theory]
    [InlineData("other", true, "not_on_roll_other_with_evidence")]
    [InlineData("other", false, "not_on_roll_other_evidence_not_required")]
    public void ReasonForRemovalField_Post16NotOnRoll_OtherSubReason_EvidenceVariant(
        string subReason, bool hasEvidence, string expected)
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "NotOnRoll", "NOR-1", DecisionTrace.Empty);
        var subAnswer = Answer("not-on-roll-reason", "A label", rawValue: subReason);
        // hasEvidence=false -> FileUpload answer present but with no files (vs. no answer at all,
        // which FR-004 defaults to _with_evidence and is covered by its own test below).
        var evidence = hasEvidence ? Answer("evidence", "", files: AnEvidenceFile()) : Answer("evidence", "", files: new List<FileRecord>());
        var ticket = consumer.BuildTicket(
            NewMessage("Remove - not-on-roll", "Post16", pincl: 0, answers: new[] { subAnswer, evidence }),
            decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == expected);
    }

    // Same evidence default as FR-004: a "not-on-roll-reason: other" answer with NO evidence
    // answer at all on the document -> _with_evidence (safer triage).
    [Fact]
    public void ReasonForRemovalField_Post16NotOnRoll_OtherSubReason_NoEvidenceAnswer_DefaultsWithEvidence()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "NotOnRoll", "NOR-1", DecisionTrace.Empty);
        var subAnswer = Answer("not-on-roll-reason", "A label", rawValue: "other");

        var ticket = consumer.BuildTicket(
            NewMessage("Remove - not-on-roll", "Post16", pincl: 0, answers: new[] { subAnswer }),
            decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "not_on_roll_other_with_evidence");
    }

    [Fact]
    public void ReasonForRemovalField_Post16NotOnRoll_MissingSubAnswer_FallsBackToNotOnRoll()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "NotOnRoll", "NOR-1", DecisionTrace.Empty);

        var ticket = consumer.BuildTicket(NewMessage("Remove - not-on-roll", "Post16", pincl: 0), decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "not_on_roll");
    }

    [Fact]
    public void ReasonForRemovalField_Ks4NotOnRoll_MapsPlain()
    {
        _ticketFieldService.GetFieldIdFromConfig(ZendeskTicketFieldConstants.ReasonForRemovalName).Returns(27L);

        var consumer = NewConsumer();
        var decision = new Decision(DecisionStatus.AutoApproved, "NotOnRoll", "NOR-1", DecisionTrace.Empty);
        var onSchoolRoll = Answer("on-school-roll", "Yes");

        var ticket = consumer.BuildTicket(
            NewMessage("Remove - not-on-roll", "KS4June", pincl: 0, answers: new[] { onSchoolRoll }),
            decision).Ticket;

        Assert.Contains(ticket.CustomFields!, f => f.Id == 27 && (string)f.Value! == "not_on_roll");
    }

    // --- helpers ---

    private static readonly DateTime WindowStart = new(2026, 6, 1);

    private static RequestDocument NewMessage(string whatToChange, params AnswerRecord[] answers) =>
        NewMessage(whatToChange, "KS4", laestab: null, matchRef: "", entryDate: null, upn: "UPN1", cypmdId: "1001", answers: answers);

    private static RequestDocument NewMessage(string whatToChange, string windowType, string? laestab = null, string matchRef = "", string? entryDate = null, string? upn = "UPN1", string cypmdId = "1001", int pincl = 0, int age = 14, params AnswerRecord[] answers) => new()
    {
        ReferenceNumber = "REF",
        CheckingWindowId = Guid.NewGuid(),
        CheckingWindowStartDate = WindowStart,
        CheckingWindowType = windowType,
        ChangeRequestId = Guid.NewGuid(),
        RequestTypeCode = whatToChange,
        SubmittedAt = DateTime.UtcNow,
        SubmittedBy = new UserDetails { UserId = "u", DisplayName = "x" },
        School = new SchoolDetails { Urn = "123456", Name = "Test School", Laestab = laestab ?? string.Empty },
        Pupil = new PupilDetails
        {
            Id = "p1", CypmdId = cypmdId, Firstname = "Bob", Surname = "Smith",
            DateOfBirth = "01/01/2010", Sex = "M", Age = age, Upn = upn, MatchRef = matchRef,
            EntryDate = entryDate ?? string.Empty, Pincl = pincl,
        },
        Answers = answers.ToList(),
    };

    private static AnswerRecord Answer(string title, string value, string? rawValue = null, List<FileRecord>? files = null) =>
        new()
        {
            QuestionId = title,
            QuestionTitle = title,
            Type = files is null ? "text" : "FileUpload",
            Value = value,
            RawValue = rawValue ?? value,
            Files = files,
        };

    private static AnswerRecord TextArea(string questionId, string value) =>
        new() { QuestionId = questionId, QuestionTitle = questionId, Type = "TextArea", Value = value, RawValue = value };

    private static RequestDocument WithMatchedPupil(RequestDocument message, string matchRef) =>
        new()
        {
            ReferenceNumber = message.ReferenceNumber,
            CheckingWindowId = message.CheckingWindowId,
            CheckingWindowStartDate = message.CheckingWindowStartDate,
            CheckingWindowType = message.CheckingWindowType,
            ChangeRequestId = message.ChangeRequestId,
            RequestTypeCode = message.RequestTypeCode,
            SubmittedAt = message.SubmittedAt,
            SubmittedBy = message.SubmittedBy,
            School = message.School,
            Pupil = message.Pupil,
            MatchedPupil = new PupilDetails
            {
                Id = "p2", CypmdId = "1002", Firstname = "Rob", Surname = "Smith",
                DateOfBirth = "01/01/2010", Sex = "M", Age = 14, Upn = "UPN2", MatchRef = matchRef,
            },
            Answers = message.Answers,
        };

    private static List<FileRecord> AnEvidenceFile() =>
        new() { new FileRecord { OriginalFileName = "evidence.pdf", StoredFileName = "s1.pdf", PageCount = 1, FileSizeBytes = 4096 } };
}
