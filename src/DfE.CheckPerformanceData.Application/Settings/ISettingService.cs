namespace DfE.CheckPerformanceData.Application.Settings;

// Settings read/write with code-declared defaults. Reads resolve the effective value
// (stored value, or the default when nothing is stored or the stored value is blank).
// Writes only accept keys declared in SettingDefinitions.
public interface ISettingService
{
    Task<List<SettingViewItem>> GetAllWithValuesAsync();
    Task<string> GetValueAsync(string key);
    Task<int> GetIntAsync(string key);
    Task<double> GetDoubleAsync(string key);
    Task<bool> GetBoolAsync(string key);
    Task SaveAsync(string key, string? value);
    // Writes all of the values or none of them.
    Task SaveManyAsync(IReadOnlyDictionary<string, string?> values);
    // Writes the values only when each key in `expected` still has that effective value (the stored
    // value, or the default when none is stored). The check and the write run in one transaction
    // under the settings write lock. Returns false, and writes nothing, when a value changed.
    Task<bool> SaveManyIfUnchangedAsync(
        IReadOnlyDictionary<string, string?> expected, IReadOnlyDictionary<string, string?> values);
}
