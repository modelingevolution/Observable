using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using ModelingEvolution.Observable.MudBlazorSample.Components;

namespace ModelingEvolution.Observable.Tests.Live;

public class ConversationTests
{
    [Fact]
    public async Task AReplyWaitsWhileReadingHistoryAndAppearsOnReturning()
    {
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        var script = context.JSInterop.SetupModule("./_content/ModelingEvolution.Observable.Blazor/live/list.js");
        script.Mode = JSRuntimeMode.Loose;
        context.Services.GetRequiredService<NavigationManager>().NavigateTo("/conversation");
        var page = context.Render<Routes>();
        var wait = TimeSpan.FromSeconds(10);
        string Last() => page.FindAll("article").Last().TextContent.Trim();
        void Press(string caption) => page.FindAll("button").Single(b => b.TextContent.Trim() == caption).Click();

        page.WaitForAssertion(() => Last().Should().Contain("#240"), wait);
        Press("Middle");
        page.WaitForAssertion(() => page.FindAll("article").Should().Contain(a => a.TextContent.Contains("#120")), wait);
        Press("Add reply");
        page.WaitForAssertion(() => page.Find("output").TextContent.Should().Be("1 new"), wait);
        Last().Should().NotContain("#241");
        Press("Latest");
        page.WaitForAssertion(() =>
        {
            Last().Should().Contain("#241");
            page.Find("output").TextContent.Should().Be("0 new");
        }, wait);
    }
}
