using DfE.CheckPerformanceData.Application.Dashboard;

namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>
/// The first values of the Contact us form for a signed-in user, from DfE Sign-in. The user can
/// change them, so they are not proof of identity.
/// </summary>
public static class ContactFormPrefill
{
    public static Dictionary<string, string[]> Values(
        ContactFormDefinition definition, IReadOnlyDictionary<ContactPrefill, string?> source)
    {
        var values = new Dictionary<string, string[]>(StringComparer.Ordinal);

        foreach (var field in ContactFormDefinitionValidator.Flatten(definition.Fields))
        {
            if (field.Prefill != ContactPrefill.None
                && source.TryGetValue(field.Prefill, out var value)
                && !string.IsNullOrWhiteSpace(value))
            {
                // DfE Sign-in can give the LAESTAB as "860/4070". The DfE number field takes digits only.
                values[field.Id] = [field.Prefill == ContactPrefill.OrganisationLaestab
                    ? LaestabNormaliser.Normalise(value)
                    : value.Trim()];
            }
        }

        return values;
    }
}
