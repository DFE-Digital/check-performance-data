using DfE.CheckPerformanceData.Application.Notify;

namespace DfE.CheckPerformanceData.UnitTests.Notify;

public sealed class NotifyModeResolverTests
{
    private static NotifyApiKeyParts AdminParts() => new("admin-key", Guid.NewGuid().ToString(), "ABCD");

    private static NotifyResolverInputs Defaults() => new(
        AdminKeyState: AdminKeyState.Readable,
        AdminKeyParts: AdminParts(),
        ConfiguredApiKey: null,
        UseFake: false,
        AdminTemplateId: Guid.NewGuid().ToString(),
        ConfiguredTemplateId: null,
        AdminReplyToId: null,
        ConfiguredReplyToId: null,
        SendingEnabled: true,
        ConfiguredLinkBaseUrl: "https://example.gov.uk",
        ConfiguredServiceLabel: "Test service");

    // ── One row per line of the mode table ──────────────────────────────

    [Fact]
    public void Live_WhenSendingOnKeyAndTemplateAndLinkBaseAreAllUsable()
    {
        var state = NotifyModeResolver.Resolve(Defaults());

        Assert.Equal(NotifyMode.Live, state.Mode);
        Assert.Equal(DirectSendBehaviour.Send, state.DirectSends);
        Assert.Equal(OutboxBehaviour.Send, state.Outbox);
        Assert.Null(state.MockReason);
    }

    [Fact]
    public void SendingOff_WhenTheSwitchIsOff()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with { SendingEnabled = false });

        Assert.Equal(NotifyMode.SendingOff, state.Mode);
        Assert.Equal(DirectSendBehaviour.Mock, state.DirectSends);
        Assert.Equal(OutboxBehaviour.Hold, state.Outbox);
        Assert.Equal(NotifyMockReason.SendingOff, state.MockReason);
    }

    [Fact]
    public void NoKey_WhenSendingOnButNoEffectiveKey()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.None, AdminKeyParts = null
        });

        Assert.Equal(NotifyMode.NoKey, state.Mode);
        Assert.Equal(NotifyMockReason.NoKey, state.MockReason);
    }

    [Fact]
    public void KeyUnreadable_WhenTheAdminKeyIsPresentButUndecryptable_AndNoConfiguredFallback()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.Unreadable, AdminKeyParts = null, ConfiguredApiKey = null
        });

        Assert.Equal(NotifyMode.KeyUnreadable, state.Mode);
        Assert.Equal(NotifyMockReason.KeyUnreadable, state.MockReason);
    }

    [Fact]
    public void NoTemplate_WhenAKeyExistsButNoEffectiveTemplateId()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with { AdminTemplateId = null, ConfiguredTemplateId = null });

        Assert.Equal(NotifyMode.NoTemplate, state.Mode);
        Assert.Equal(NotifyMockReason.NoTemplate, state.MockReason);
    }

    [Fact]
    public void NoLinkBase_WhenTheConfiguredLinkBaseIsNotAnAbsoluteHttpUrl()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with { ConfiguredLinkBaseUrl = "/relative" });

        Assert.Equal(NotifyMode.NoLinkBase, state.Mode);
        Assert.Equal(NotifyMockReason.NoLinkBase, state.MockReason);
    }

    // ── Precedence and source rules ──────────────────────────────────────

    [Fact]
    public void SendingOffTakesPrecedenceOverNoKey()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            SendingEnabled = false, AdminKeyState = AdminKeyState.None, AdminKeyParts = null
        });

        Assert.Equal(NotifyMode.SendingOff, state.Mode);
    }

    [Fact]
    public void AdminKeyBeatsConfiguredKey()
    {
        var adminParts = AdminParts();
        var configuredKey = $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}";

        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.Readable, AdminKeyParts = adminParts, ConfiguredApiKey = configuredKey
        });

        Assert.Equal(ValueSource.Admin, state.KeySource);
        Assert.Equal(adminParts.Name, state.KeyName);
    }

    [Fact]
    public void ConfiguredKeyIgnoredWhenUseFake()
    {
        var configuredKey = $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}";

        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.None, AdminKeyParts = null, ConfiguredApiKey = configuredKey, UseFake = true
        });

        Assert.Equal(ValueSource.None, state.KeySource);
        Assert.Equal(NotifyMode.NoKey, state.Mode);
    }

    [Fact]
    public void ConfiguredKeyUsedWhenNotUseFake()
    {
        var configuredKey = $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}";

        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.None, AdminKeyParts = null, ConfiguredApiKey = configuredKey, UseFake = false
        });

        Assert.Equal(ValueSource.Configuration, state.KeySource);
        Assert.Equal("configured", state.KeyName);
    }

    [Fact]
    public void AdminTemplateIdBeatsConfigured()
    {
        var adminId = Guid.NewGuid().ToString();
        var configuredId = Guid.NewGuid().ToString();

        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminTemplateId = adminId, ConfiguredTemplateId = configuredId
        });

        Assert.Equal(ValueSource.Admin, state.TemplateIdSource);
        Assert.Equal(adminId, state.TemplateId);
    }

    [Fact]
    public void MalformedConfiguredTemplateId_IsIgnoredAndWarnedByNameOnly()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminTemplateId = null, ConfiguredTemplateId = "not-a-guid-at-all"
        });

        Assert.Equal(NotifyMode.NoTemplate, state.Mode);
        Assert.Contains("ConfiguredTemplateId", state.ConfiguredValueWarnings);
        Assert.DoesNotContain(state.ConfiguredValueWarnings, w => w.Contains("not-a-guid-at-all"));
    }

    [Fact]
    public void UnreadableAdminKeyWithConfiguredFallback_UsesConfigured_AndFlagsAdminKeyUnreadable()
    {
        var configuredKey = $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}";

        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.Unreadable, AdminKeyParts = null,
            ConfiguredApiKey = configuredKey, UseFake = false
        });

        Assert.Equal(ValueSource.Configuration, state.KeySource);
        Assert.NotEqual(NotifyMode.KeyUnreadable, state.Mode);
        // AdminKeyUnreadable is a dedicated flag, not a generic "configuration has a
        // malformed value" warning — it's the admin-entered key that's unreadable, and
        // configuration has nothing wrong with it here.
        Assert.True(state.AdminKeyUnreadable);
        Assert.DoesNotContain("AdminApiKeyUnreadable", state.ConfiguredValueWarnings);
    }

    [Fact]
    public void UnreadableAdminKeyWithNoFallback_FlagsAdminKeyUnreadable()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.Unreadable, AdminKeyParts = null, ConfiguredApiKey = null
        });

        Assert.Equal(NotifyMode.KeyUnreadable, state.Mode);
        Assert.True(state.AdminKeyUnreadable);
    }

    [Fact]
    public void ReadableAdminKey_DoesNotFlagAdminKeyUnreadable()
    {
        var state = NotifyModeResolver.Resolve(Defaults());

        Assert.False(state.AdminKeyUnreadable);
    }

    [Fact]
    public void NoKeyOnUseFakeHost_SimulatesOutbox()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.None, AdminKeyParts = null, UseFake = true
        });

        Assert.Equal(OutboxBehaviour.Simulate, state.Outbox);
    }

    [Fact]
    public void NoKeyOnRealHost_HoldsOutbox()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = AdminKeyState.None, AdminKeyParts = null, UseFake = false
        });

        Assert.Equal(OutboxBehaviour.Hold, state.Outbox);
    }

    [Fact]
    public void LinkBaseNotAbsolute_RefusesLive()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with { ConfiguredLinkBaseUrl = "not a url" });

        Assert.NotEqual(NotifyMode.Live, state.Mode);
        Assert.Equal(NotifyMode.NoLinkBase, state.Mode);
    }

    [Fact]
    public void LinkBaseValid_IsTrackedIndependentlyOfWhichModeWins()
    {
        var sendingOffWithBadLinkBase = NotifyModeResolver.Resolve(Defaults() with
        {
            SendingEnabled = false, ConfiguredLinkBaseUrl = "not a url"
        });

        Assert.Equal(NotifyMode.SendingOff, sendingOffWithBadLinkBase.Mode);
        Assert.False(sendingOffWithBadLinkBase.LinkBaseValid);
    }

    [Fact]
    public void LinkBaseValid_IsTrueWhenTheConfiguredLinkBaseIsUsable()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with { SendingEnabled = false });

        Assert.True(state.LinkBaseValid);
    }

    [Fact]
    public void ServiceLabel_Trimmed()
    {
        var state = NotifyModeResolver.Resolve(Defaults() with { ConfiguredServiceLabel = "  Padded label  " });

        Assert.Equal("Padded label", state.ServiceLabel);
    }

    [Fact]
    public void ServiceLabel_BlankFallsBackByMode()
    {
        var live = NotifyModeResolver.Resolve(Defaults() with { ConfiguredServiceLabel = "  " });
        var notSending = NotifyModeResolver.Resolve(Defaults() with { ConfiguredServiceLabel = "  ", SendingEnabled = false });

        Assert.Equal(NotifyRuntimeState.UnlabelledLiveLabel, live.ServiceLabel);
        Assert.Equal(NotifyRuntimeState.UnlabelledNotSendingLabel, notSending.ServiceLabel);
    }

    [Fact]
    public void Warnings_NeverContainAValue()
    {
        const string recognisableConfiguredValue = "this-should-never-appear-in-a-warning";

        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminTemplateId = null, ConfiguredTemplateId = recognisableConfiguredValue,
            AdminReplyToId = null, ConfiguredReplyToId = recognisableConfiguredValue
        });

        var allWarningText = string.Join(" ", state.ConfiguredValueWarnings);
        Assert.DoesNotContain(recognisableConfiguredValue, allWarningText);
    }

    // ── Whether removing the stored key leaves a configured key to fall back on ──

    [Theory]
    [InlineData(AdminKeyState.Readable, true, false, true)]
    [InlineData(AdminKeyState.Unreadable, true, false, true)]
    [InlineData(AdminKeyState.None, true, false, true)]
    [InlineData(AdminKeyState.Readable, true, true, false)]
    [InlineData(AdminKeyState.Readable, false, false, false)]
    public void ConfiguredKeyFallback_NeedsAValidConfiguredKey_AndNoFakeClient(
        AdminKeyState adminKeyState, bool validConfiguredKey, bool useFake, bool expected)
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = adminKeyState,
            AdminKeyParts = adminKeyState == AdminKeyState.Readable ? AdminParts() : null,
            ConfiguredApiKey = validConfiguredKey ? $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}" : "not-a-key",
            UseFake = useFake
        });

        Assert.Equal(expected, state.ConfiguredKeyFallback);
    }

    // ── The configured key, shown beside an admin key so the API key page can say what it overrides ──

    [Theory]
    [InlineData(AdminKeyState.Readable)]
    [InlineData(AdminKeyState.Unreadable)]
    [InlineData(AdminKeyState.None)]
    public void ConfiguredKey_GivesTheConfiguredKeysOwnNameAndLast4_WhateverTheAdminKey(AdminKeyState adminKeyState)
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            AdminKeyState = adminKeyState,
            AdminKeyParts = adminKeyState == AdminKeyState.Readable ? AdminParts() : null,
            ConfiguredApiKey = $"configured-{Guid.NewGuid()}-00000000-0000-0000-0000-00000000beef"
        });

        Assert.NotNull(state.ConfiguredKey);
        Assert.Equal("configured", state.ConfiguredKey!.Name);
        Assert.Equal("beef", state.ConfiguredKey.Last4);
    }

    [Theory]
    [InlineData("not-a-key", false)]
    [InlineData(null, false)]
    [InlineData("valid", true)]
    public void ConfiguredKey_IsNull_WhenTheConfiguredKeyIsMissingMalformedOrTheFakeClientIsOn(
        string? configured, bool useFake)
    {
        var state = NotifyModeResolver.Resolve(Defaults() with
        {
            ConfiguredApiKey = configured == "valid" ? $"configured-{Guid.NewGuid()}-{Guid.NewGuid()}" : configured,
            UseFake = useFake
        });

        Assert.Null(state.ConfiguredKey);
    }
}
