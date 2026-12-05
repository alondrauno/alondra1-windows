using HeyGenda.Core.Tasks;
using Xunit;

namespace HeyGenda.Tests;

/// <summary>AL1-SPEC-0014 T18 / shared lists spec V2.1 §3.9: the plan decides whether files can be added.</summary>
public sealed class AttachmentAccessTests
{
    [Theory]
    [InlineData("available", AttachmentAccess.Available, true)]
    [InlineData("recovery", AttachmentAccess.Recovery, false)]
    [InlineData("unavailable", AttachmentAccess.Unavailable, false)]
    public void The_server_value_decides_whether_files_can_be_added(string value, AttachmentAccess expected, bool canAdd)
    {
        Assert.Equal(expected, AttachmentAccessRules.Parse(value));
        Assert.Equal(canAdd, AttachmentAccessRules.CanAdd(expected));
    }

    [Fact]
    public void Without_an_account_files_stay_local_and_can_be_added()
    {
        Assert.True(AttachmentAccessRules.CanAdd(AttachmentAccess.Local));
        Assert.Null(AttachmentAccessRules.Parse(null));
        Assert.Null(AttachmentAccessRules.Parse("something-new"));
    }

    [Fact]
    public void The_note_is_the_same_as_on_the_web_and_android()
    {
        Assert.Equal("Attachments are part of Personal and Friends & Family. Your tasks and lists are not affected.", AttachmentAccessRules.PlanNote);
    }
}
