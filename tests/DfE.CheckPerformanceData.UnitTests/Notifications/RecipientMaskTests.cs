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

    [Fact]
    public void MaskIdentity_MasksAnAddress_AndLeavesADisplayNameOrOpaqueIdAlone()
    {
        Assert.Equal("j•••@g•••.com", RecipientMask.MaskIdentity("  Jane.Smith@Gmail.com "));
        Assert.Equal("Jane Admin", RecipientMask.MaskIdentity("Jane Admin"));
        Assert.Equal("system", RecipientMask.MaskIdentity("system"));
        Assert.Null(RecipientMask.MaskIdentity(null));
    }
}
