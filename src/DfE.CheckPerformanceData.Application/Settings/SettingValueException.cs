namespace DfE.CheckPerformanceData.Application.Settings;

/// <summary>
/// A setting value that its rule refuses, such as a digest hour outside 0 to 23. The message is
/// the error text for the person who typed the value.
/// </summary>
public sealed class SettingValueException(string key, string message) : ArgumentException(message)
{
    public string Key { get; } = key;
}
