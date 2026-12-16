using System.Text;
using System.Text.RegularExpressions;

namespace DfE.CheckPerformanceData.Application.Notifications;

/// <summary>
/// Whether a mailing list's sign-up form asks for a first and last name. Stored as the name so a
/// new value does not renumber existing rows, the same convention as DigestCadence.
/// </summary>
public enum NameCollection
{
    None,
    Optional,
    Required
}
