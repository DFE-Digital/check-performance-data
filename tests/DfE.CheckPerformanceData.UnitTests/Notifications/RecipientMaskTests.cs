using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class RecipientMaskTests
{
    [Fact]
    public void Mask_TypicalAddress_ShowsOnlyTheFirstCharacterOfEachPart()
    {
        Assert.Equal("j•••@g•••.com", RecipientMask.Mask("jane.smith@gmail.com"));
    }

    [Fact]
    public void Mask_ShortDomainLabel_StillMasks()
    {
        Assert.Equal("a•••@b•••.uk", RecipientMask.Mask("a@b.co.uk"));
    }

    [Fact]
    public void Mask_VeryShortAddress_DoesNotThrow()
    {
        var masked = RecipientMask.Mask("x@y.z");

        Assert.False(string.IsNullOrEmpty(masked));
    }

    [Fact]
    public void Fingerprint_Null_ReturnsDash()
    {
        Assert.Equal("—", RecipientMask.Fingerprint(null));
    }

    [Fact]
    public void Fingerprint_ReturnsFirstEightCharacters()
    {
        Assert.Equal("ABCDEF01", RecipientMask.Fingerprint("ABCDEF0123456789"));
    }
}
