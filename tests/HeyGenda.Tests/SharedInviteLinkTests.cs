using HeyGenda.Core;
using HeyGenda.Core.Cloud;

namespace HeyGenda.Tests;

/// <summary>Invitation links that open the Windows app (shared lists spec V2.1 §3.3) and the hand-over to a running app.</summary>
public class SharedInviteLinkTests
{
    private const string Token = "a1l_Abc-def_0123456789xyz";

    [Fact]
    public void TakesTheCodeFromThisBuildsLinksAndTheEmailLink()
    {
        var scheme = SharedInviteLink.Scheme;
        Assert.Equal(BuildEnvironment.IsDev ? "alondra1-dev" : "heygenda", scheme);
        Assert.Equal(Token, SharedInviteLink.TokenFrom($"{scheme}://shared/join#{Token}"));
        Assert.Equal(Token, SharedInviteLink.TokenFrom($"{scheme}://shared/join/?token={Token}"));
        Assert.Equal(Token, SharedInviteLink.TokenFrom($"https://app.alondra1.dev/shared/join#{Token}"));
    }

    [Theory]
    [InlineData("--home=C:/x")]
    [InlineData("heygenda-other://shared/join#a1l_Abc-def_0123456789xyz")] // another app's scheme
    [InlineData("http://app.alondra1.dev/shared/join#a1l_Abc-def_0123456789xyz")] // not https
    [InlineData("https://app.alondra1.dev/shared/other#a1l_Abc-def_0123456789xyz")]
    [InlineData("https://app.alondra1.dev/shared/join#a1l_short")]
    [InlineData("https://app.alondra1.dev/shared/join#a1l_has spaces and <tags>")]
    [InlineData("")]
    [InlineData(null)]
    public void AnythingElseIsNotAnInvitation(string? argument) => Assert.Null(SharedInviteLink.TokenFrom(argument));

    [Fact]
    public async Task ARunningAppTakesTheLinkAndOtherwiseThisProcessOpensIt()
    {
        var name = "HeyGenda-links-test-" + Guid.NewGuid().ToString("N");
        Assert.False(LinkForwarding.TryHandOver("x", name, timeoutMs: 200)); // nobody listens: open it here

        using var stop = new CancellationTokenSource();
        var received = new TaskCompletionSource<string>();
        LinkForwarding.Listen(link => received.TrySetResult(link), stop.Token, name);
        var link = $"{SharedInviteLink.Scheme}://shared/join#{Token}";
        var handed = false;
        for (var attempt = 0; attempt < 20 && !handed; attempt++)
            handed = LinkForwarding.TryHandOver(link, name, timeoutMs: 500);
        Assert.True(handed);
        Assert.Equal(link, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await stop.CancelAsync();
    }
}
