namespace DfE.CheckPerformanceData.Application.RulesEngine;

/// <summary>
/// Plain words for each field in <see cref="FieldCatalogue"/>. The admin request details page
/// uses them to explain a decision (#882). A test makes sure each catalogue field has words.
/// </summary>
public static class FieldLabels
{
    public static readonly IReadOnlyDictionary<string, string> All =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["checkingWindowType"] = "Checking window type",
            ["requestType"] = "Request type",
            ["inclusionFlag"] = "Inclusion code (Pincl)",
            ["firstLanguage"] = "First language",
            ["countryOfOrigin"] = "Country the pupil came from",
            ["isAddBack"] = "Pupil was added back (Pincl 403)",
            ["schoolAdmissionDate"] = "Date the pupil started at this school",
            ["firstSchoolAdmissionDate"] = "Date the pupil first started school in England",
            ["dateOfArrivalInEngland"] = "Date the pupil arrived in England",
            ["hasSupportingEvidence"] = "Supporting evidence given",
            ["dateOfPermanentExclusion"] = "Date of permanent exclusion",
            ["dateOfRemoval"] = "Date removed from roll",
            ["dateAddedToRoll"] = "Date added to roll",
            ["yearGroupChange"] = "Year group change",
            ["removalReasonAtSchool"] = "Reason the pupil is not on roll",
            ["childMissingEducationGround"] = "Reason the pupil was removed",
            ["hadSocialCareInvolvement"] = "Social care involvement",
            ["hadRecentPoliceInvolvement"] = "Recent police involvement",
            ["hasBeenDetainedInPrison"] = "Detained in prison",
            ["hasSatExamsAsYear11"] = "Sat exams in year 11",
            ["hasSatExamsAsYear6"] = "Sat assessments in year 6",
            ["hasTerminalIllness"] = "Terminal illness",
            ["hasCriticalIllness12mPlus"] = "Critical illness for 12 months or more",
            ["hasRecentLifeChangingDiagnosis"] = "Recent life-changing diagnosis",
            ["hasRecentLifeChangingInjury"] = "Recent life-changing injury",
            ["underInvestigation12mPlus"] = "Under investigation for 12 months or more",
            ["illnessHasSevereProfoundEffect"] = "Illness has a severe or profound effect",
            ["whereaboutsKnown"] = "Whereabouts known",
            ["locatedAfterReasonableEfforts"] = "Found after reasonable efforts",
            ["isContinuingKS2Studies"] = "Continuing KS2 studies",
            ["pupilAge"] = "Pupil age",
        };

    /// <summary>The words for <paramref name="field"/>, or the field name when it has none.</summary>
    public static string For(string? field) =>
        field is not null && All.TryGetValue(field, out var label) ? label : field ?? string.Empty;
}
