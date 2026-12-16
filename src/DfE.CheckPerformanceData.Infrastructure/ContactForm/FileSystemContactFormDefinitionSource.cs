using System.Text.Json;
using System.Text.Json.Serialization;
using DfE.CheckPerformanceData.Application.ContactForm;

namespace DfE.CheckPerformanceData.Infrastructure.ContactForm;

/// <summary>
/// Reads the Contact us form definition from <c>{contentRootPath}/Data/ContactForm/contact-form.json</c>,
/// which ships in the image. It reads the file once. A missing or broken file throws: it is a
/// build mistake, and the form cannot work without it.
/// </summary>
public sealed class FileSystemContactFormDefinitionSource(string contentRootPath) : IContactFormDefinitionSource
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lazy<ContactFormDefinition> _definition = new(() => Load(contentRootPath));

    public static string DefinitionPath(string contentRootPath) =>
        Path.Combine(contentRootPath, "Data", "ContactForm", "contact-form.json");

    public ContactFormDefinition Get() => _definition.Value;

    public static ContactFormDefinition Load(string contentRootPath)
    {
        var json = File.ReadAllText(DefinitionPath(contentRootPath));
        return JsonSerializer.Deserialize<ContactFormDefinition>(json, JsonOptions)
            ?? throw new InvalidOperationException("The Contact us form definition is empty.");
    }
}
