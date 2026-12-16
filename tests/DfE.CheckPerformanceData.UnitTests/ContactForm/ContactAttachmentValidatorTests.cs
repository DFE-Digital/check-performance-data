using DfE.CheckPerformanceData.Application.ContactForm;

namespace DfE.CheckPerformanceData.Application.UnitTests.ContactForm;

public sealed class ContactAttachmentValidatorTests
{
    private static readonly ContactFormSettings Settings = new() { MaxFiles = 2, MaxFileBytes = 1024 };

    private static readonly byte[] Xlsx = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00];
    private static readonly byte[] Xls = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0];
    private static readonly byte[] Pdf = "%PDF-1.7"u8.ToArray();
    private static readonly byte[] Csv = "UPN,Name\nA123,Sam"u8.ToArray();

    private static string? Validate(params ContactAttachment[] files) => ContactAttachmentValidator.Validate(files, Settings);

    [Fact]
    public void No_files_is_valid() => Assert.Null(Validate());

    [Theory]
    [InlineData("results.xlsx")]
    [InlineData("results.xls")]
    [InlineData("screen.png")]
    [InlineData("screen.jpg")]
    [InlineData("screen.JPEG")]
    [InlineData("letter.pdf")]
    [InlineData("results.csv")]
    public void An_allowed_file_with_matching_content_is_valid(string name)
    {
        var content = Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".xlsx" => Xlsx,
            ".xls" => Xls,
            ".png" => Png,
            ".jpg" or ".jpeg" => Jpeg,
            ".pdf" => Pdf,
            _ => Csv,
        };

        Assert.Null(Validate(new ContactAttachment(name, content)));
    }

    [Fact]
    public void Too_many_files_is_an_error() =>
        Assert.Equal("You can attach up to 2 files",
            Validate(new("a.pdf", Pdf), new("b.pdf", Pdf), new("c.pdf", Pdf)));

    [Fact]
    public void A_file_over_the_size_limit_is_an_error() =>
        Assert.Contains("must be smaller than",
            Validate(new ContactAttachment("big.pdf", [.. Pdf, .. new byte[1024]])));

    [Fact]
    public void An_empty_file_is_an_error() =>
        Assert.Equal("The selected file empty.pdf is empty", Validate(new ContactAttachment("empty.pdf", [])));

    [Fact]
    public void A_file_type_that_is_not_allowed_is_an_error() =>
        Assert.StartsWith("The selected file run.exe must be a", Validate(new ContactAttachment("run.exe", Pdf)));

    [Fact]
    public void A_file_whose_content_does_not_match_its_extension_is_an_error() =>
        Assert.Equal("The selected file fake.pdf is not a real PDF file", Validate(new ContactAttachment("fake.pdf", Png)));

    [Fact]
    public void A_csv_with_binary_content_is_an_error() =>
        Assert.NotNull(Validate(new ContactAttachment("fake.csv", [0x41, 0x00, 0x42])));

    [Theory]
    [InlineData(@"C:\Users\me\results.xlsx", "results.xlsx")]
    [InlineData("../../etc/passwd.csv", "passwd.csv")]
    [InlineData("", "attachment")]
    public void SafeFileName_removes_the_path(string input, string expected) =>
        Assert.Equal(expected, ContactAttachmentValidator.SafeFileName(input));

    [Fact]
    public void SafeFileName_cuts_a_long_name_and_keeps_the_extension()
    {
        var name = ContactAttachmentValidator.SafeFileName(new string('a', 300) + ".xlsx");

        Assert.Equal(200, name.Length);
        Assert.EndsWith(".xlsx", name);
    }

    [Fact]
    public void SafeFileName_cuts_a_name_whose_extension_is_longer_than_the_limit()
    {
        var name = ContactAttachmentValidator.SafeFileName("a." + new string('x', 250));

        Assert.Equal(200, name.Length);
    }
}
