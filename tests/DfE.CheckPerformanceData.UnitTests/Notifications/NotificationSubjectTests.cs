using DfE.CheckPerformanceData.Application.Notifications;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

public sealed class NotificationSubjectTests
{
    [Fact]
    public void MaxLength_IsTheTemplateSubjectLimit() =>
        Assert.Equal(EmailTemplateValidator.SubjectMaxLength, NotificationSubject.MaxLength);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(NotificationSubject.MaxLength)]
    public void Fit_LeavesASubjectThatFitsAsItIs(int length)
    {
        var subject = new string('a', length);

        Assert.Same(subject, NotificationSubject.Fit(subject));
    }

    [Theory]
    [InlineData(NotificationSubject.MaxLength + 1)]
    [InlineData(NotificationSubject.MaxLength * 3)]
    public void Fit_CutsALongerSubjectToTheColumn(int length)
    {
        var subject = new string('a', length);

        Assert.Equal(new string('a', NotificationSubject.MaxLength), NotificationSubject.Fit(subject));
    }

    [Fact]
    public void Fit_DoesNotSplitASurrogatePair()
    {
        // The emoji is two chars: its high surrogate is the last char that would fit.
        var subject = new string('a', NotificationSubject.MaxLength - 1) + "\U0001F600" + "tail";

        var fitted = NotificationSubject.Fit(subject);

        Assert.Equal(NotificationSubject.MaxLength - 1, fitted.Length);
        Assert.False(char.IsHighSurrogate(fitted[^1]));
    }
}
