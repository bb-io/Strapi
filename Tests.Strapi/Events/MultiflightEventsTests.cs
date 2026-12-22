using System.Reflection;
using Apps.Strapi.Constants;
using Apps.Strapi.Events;
using Apps.Strapi.Events.Models;
using Blackbird.Applications.SDK.Blueprints;
using Blackbird.Applications.SDK.Blueprints.Interfaces.CMS;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Authentication;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.Sdk.Common.Polling;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Tests.Strapi.Base;

namespace Tests.Strapi.Events;

[TestClass]
public class MultiflightEventsTests
{
    private static InvocationContext CreateContext(FakeApiServer server) => new()
    {
        AuthenticationCredentialsProviders =
        [
            new AuthenticationCredentialsProvider(CredNames.BaseUrl, server.Url),
            new AuthenticationCredentialsProvider(CredNames.ApiToken, "token")
        ]
    };

    private static IEnumerable<object[]> PollingEventMethods => typeof(ContentPollingList).Assembly.GetTypes()
        .SelectMany(type => type.GetMethods())
        .Where(method => method.GetCustomAttribute<PollingEventAttribute>() is not null)
        .Select(method => new object[] { method.DeclaringType!, method.Name });

    [TestMethod]
    [DynamicData(nameof(PollingEventMethods))]
    public void PollingEvent_StartsOneFlightPerItem(Type eventList, string methodName)
    {
        var method = eventList.GetMethod(methodName)!;
        var outputType = GetOutputType(method);

        Assert.IsNotNull(method.GetCustomAttribute<MultipleEventsAttribute>());
        Assert.IsTrue(outputType.IsGenericType && outputType.GetGenericTypeDefinition() == typeof(List<>), $"Output is {outputType.Name}");
    }

    [TestMethod]
    [DynamicData(nameof(PollingEventMethods))]
    public async Task PollingEvent_FirstPoll_OnlyStoresBaseline(Type eventList, string methodName)
    {
        using var server = new FakeApiServer(_ => "{}");
        var method = eventList.GetMethod(methodName)!;
        var arguments = method.GetParameters().Select(p => Activator.CreateInstance(p.ParameterType)).ToArray();

        dynamic poll = method.Invoke(Activator.CreateInstance(eventList, CreateContext(server)), arguments)!;
        var response = await poll;

        Assert.IsFalse((bool)response.FlyBird);
        Assert.IsNotNull((object?)response.Memory);
    }

    [TestMethod]
    public void BlueprintEvent_ReturnsSingleContentItems()
    {
        var method = typeof(ContentPollingList).GetMethod(nameof(ContentPollingList.OnContentCreatedOrUpdatedAsync))!;
        var blueprint = method.GetCustomAttributesData().Single(x => x.AttributeType == typeof(BlueprintEventDefinitionAttribute));

        Assert.AreEqual(BlueprintEvent.ContentCreatedOrUpdated, (BlueprintEvent)blueprint.ConstructorArguments.Single().Value!);
        Assert.IsTrue(typeof(IDownloadContentInput).IsAssignableFrom(GetOutputType(method).GetGenericArguments().Single()));
    }

    [TestMethod]
    public async Task OnContentCreatedOrUpdated_ReturnsEachLanguageOnceWithItsDetails()
    {
        using var server = new FakeApiServer(_ => """
            {"data":[
                {"documentId":"home","locale":"en","title":"Home","createdAt":"2026-01-01T10:00:00.000Z","updatedAt":"2026-01-02T10:00:00.000Z","publishedAt":"2026-01-03T10:00:00.000Z"},
                {"documentId":"home","locale":"en","title":"Home"},
                {"documentId":"home","locale":"fr","title":"Accueil"}
            ],"meta":{"pagination":{"pageCount":1}}}
            """);

        var response = await new ContentPollingList(CreateContext(server)).OnContentCreatedOrUpdatedAsync(CreateRequest(), Filters);

        Assert.IsTrue(response.FlyBird);
        CollectionAssert.AreEqual(new[] { ("home", "en"), ("home", "fr") }, response.Result!.Select(item => (item.ContentId, item.Locale!)).ToArray());

        var item = response.Result![0];
        Assert.AreEqual("pages", item.ContentTypeId);
        Assert.AreEqual("Home", item.Title);
        Assert.AreNotEqual(default, item.CreatedAt);
        Assert.AreNotEqual(default, item.UpdatedAt);
        Assert.IsNotNull(item.PublishedAt);
    }

    [TestMethod]
    public async Task ConsecutivePolls_DoNotOverlap()
    {
        using var server = new FakeApiServer(_ => """{"data":[],"meta":{"pagination":{"pageCount":1}}}""");
        var events = new ContentPollingList(CreateContext(server));

        var updated = await events.OnContentCreatedOrUpdatedAsync(CreateRequest(), Filters);
        var published = await events.OnContentPublishedAsync(CreateRequest(), Filters);

        var requests = server.Requests.Select(request => request.PathAndQuery).ToList();
        Assert.IsFalse(updated.FlyBird);
        StringAssert.Contains(requests[0], "[updatedAt][$gte]=2026-01-01T10:00:00.700Z");
        StringAssert.Contains(requests[0], $"filters[updatedAt][$lt]={updated.Memory!.LastPollingTime:yyyy-MM-ddTHH:mm:ss.fffZ}");
        StringAssert.Contains(requests[1], "[publishedAt][$gte]=2026-01-01T10:00:00.700Z");
        StringAssert.Contains(requests[1], $"filters[publishedAt][$lt]={published.Memory!.LastPollingTime:yyyy-MM-ddTHH:mm:ss.fffZ}");
    }

    private static Type GetOutputType(MethodInfo method) =>
        method.ReturnType.GetGenericArguments().Single().GetGenericArguments().Last();

    private static ContentFilters Filters => new() { ContentTypeIds = ["pages"] };

    private static PollingEventRequest<DateMemory> CreateRequest() => new()
    {
        Memory = new DateMemory { LastPollingTime = new DateTime(2026, 1, 1, 10, 0, 0, 700, DateTimeKind.Utc) }
    };
}
