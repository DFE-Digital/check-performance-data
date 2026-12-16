namespace DfE.CheckPerformanceData.Application.ContactForm;

/// <summary>A file that the user attached to the Contact us form.</summary>
public sealed record ContactAttachment(string FileName, byte[] Content);

/// <summary>
/// Checks the files attached to the Contact us form: the number of files, the size, the file
/// extension, and that the first bytes match the extension. Zendesk scans each attachment for
/// malware when it receives it.
/// </summary>
public static class ContactAttachmentValidator
{
    private const int MaxFileNameLength = 200;
    private const int TextSampleBytes = 8 * 1024;

    private static readonly byte[] Pdf = "%PDF-"u8.ToArray();
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] OleCompound = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    /// <summary>Returns an error message, or null when the files are acceptable.</summary>
    public static string? Validate(IReadOnlyList<ContactAttachment> files, ContactFormSettings settings)
    {
        if (files.Count > settings.MaxFiles)
            return $"You can attach up to {settings.MaxFiles} files";

        foreach (var file in files)
        {
            var name = SafeFileName(file.FileName);
            var extension = Path.GetExtension(name).ToLowerInvariant();

            if (file.Content.Length == 0)
                return $"The selected file {name} is empty";

            if (file.Content.LongLength > settings.MaxFileBytes)
                return $"The selected file {name} must be smaller than {settings.MaxFileBytes / (1024 * 1024)}MB";

            if (!settings.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                return $"The selected file {name} must be a {AllowedList(settings)}";

            if (!ContentMatches(extension, file.Content))
                return $"The selected file {name} is not a real {extension.TrimStart('.').ToUpperInvariant()} file";
        }

        return null;
    }

    /// <summary>The file name without a path, cut to a safe length.</summary>
    public static string SafeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName.Replace('\\', '/')).Trim();
        if (name.Length == 0)
            name = "attachment";
        if (name.Length <= MaxFileNameLength)
            return name;

        // A very long extension is not an allowed type, so validation refuses the file. Cut the
        // whole name, so that the slice length is never negative.
        var extension = Path.GetExtension(name);
        if (extension.Length >= MaxFileNameLength)
            return name[..MaxFileNameLength];
        return name[..(MaxFileNameLength - extension.Length)] + extension;
    }

    private static string AllowedList(ContactFormSettings settings)
    {
        var names = settings.AllowedExtensions
            .Select(e => e.TrimStart('.').ToUpperInvariant())
            .Distinct()
            .ToList();
        return names.Count == 1 ? names[0] : string.Join(", ", names[..^1]) + " or " + names[^1];
    }

    private static bool ContentMatches(string extension, byte[] content) => extension switch
    {
        ".pdf" => StartsWith(content, Pdf),
        ".png" => StartsWith(content, Png),
        ".jpg" or ".jpeg" => StartsWith(content, Jpeg),
        ".xlsx" or ".docx" => StartsWith(content, Zip),
        ".xls" or ".doc" => StartsWith(content, OleCompound),
        ".csv" or ".txt" => IsText(content),
        // An extension without a known signature is not accepted (fail closed).
        _ => false,
    };

    private static bool StartsWith(byte[] content, byte[] signature) =>
        content.Length >= signature.Length && content.AsSpan(0, signature.Length).SequenceEqual(signature);

    // A text file has no NUL bytes. The check accepts any 8-bit encoding, because Excel can
    // save a CSV in Windows-1252 and not in UTF-8. (UTF-16 text has NUL bytes, so it fails.)
    private static bool IsText(byte[] content) =>
        !content.AsSpan(0, Math.Min(content.Length, TextSampleBytes)).Contains((byte)0);
}
