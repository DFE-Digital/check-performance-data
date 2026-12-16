namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>Gives the Contact us form definition. Infrastructure reads it from the image.</summary>
public interface IContactFormDefinitionSource
{
    ContactFormDefinition Get();
}
