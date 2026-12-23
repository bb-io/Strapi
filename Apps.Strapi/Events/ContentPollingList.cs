using Apps.Strapi.Events.Models;
using Apps.Strapi.Models.Responses;
using Apps.Strapi.Utils;
using Blackbird.Applications.SDK.Blueprints;
using Blackbird.Applications.Sdk.Common;
using Blackbird.Applications.Sdk.Common.Invocation;
using Blackbird.Applications.Sdk.Common.Polling;
using Newtonsoft.Json.Linq;
using RestSharp;

namespace Apps.Strapi.Events;

[PollingEventList("Content")]
public class ContentPollingList(InvocationContext invocationContext) : Invocable(invocationContext)
{
    private const string PollingDateFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    [PollingEvent("On content created or updated", Description = "Periodically checks for new or updated content. Each content item starts its own flight."), MultipleEvents]
    [BlueprintEventDefinition(BlueprintEvent.ContentCreatedOrUpdated)]
    public async Task<PollingEventResponse<DateMemory, List<PollingDocumentResponse>>> OnContentCreatedOrUpdatedAsync(
        PollingEventRequest<DateMemory> request,
        [PollingEventParameter] ContentFilters contentRequest)
    {
        return await ProcessPollingRequest(request, contentRequest, (apiRequest, from, to) =>
        {
            apiRequest.AddQueryParameter("filters[$or][0][createdAt][$gte]", from);
            apiRequest.AddQueryParameter("filters[$or][1][updatedAt][$gte]", from);
            apiRequest.AddQueryParameter("filters[updatedAt][$lt]", to);
        });
    }

    [PollingEvent("On content published", Description = "Periodically checks for newly published content. Each content item starts its own flight."), MultipleEvents]
    public async Task<PollingEventResponse<DateMemory, List<PollingDocumentResponse>>> OnContentPublishedAsync(PollingEventRequest<DateMemory> request,
        [PollingEventParameter] ContentFilters contentRequest)
    {
        return await ProcessPollingRequest(request, contentRequest, (apiRequest, from, to) =>
        {
            apiRequest.AddQueryParameter("filters[$or][0][publishedAt][$gte]", from);
            apiRequest.AddQueryParameter("filters[publishedAt][$lt]", to);
        });
    }

    private async Task<PollingEventResponse<DateMemory, List<PollingDocumentResponse>>> ProcessPollingRequest(
        PollingEventRequest<DateMemory> request,
        ContentFilters contentRequest,
        Action<RestRequest, string, string> addTimeFilters)
    {
        if (request.Memory == null)
        {
            return new()
            {
                Result = null,
                FlyBird = false,
                Memory = new DateMemory
                {
                    LastPollingTime = DateTime.UtcNow
                }
            };
        }

        // Each poll covers [last polling time, polling time), so an item cannot be returned by two polls.
        var pollingTime = DateTime.UtcNow;
        var from = request.Memory.LastPollingTime.ToString(PollingDateFormat);
        var to = pollingTime.ToString(PollingDateFormat);

        var contentList = new List<PollingDocumentResponse>();
        foreach (var contentTypeId in contentRequest.ContentTypeIds)
        {
            try
            {
                var apiRequest = BuildBaseApiRequest(contentTypeId, contentRequest);
                addTimeFilters.Invoke(apiRequest, from, to);

                var result = await Client.PaginateAsync<JObject>(apiRequest);
                var currentContentList = result.ToContentListResponse(contentTypeId);
                var contentListWithType = currentContentList
                    .Select(content => new PollingDocumentResponse(content))
                    .ToList();

                contentList.AddRange(contentListWithType);
            }
            catch (Exception ex)
            {
                InvocationContext.Logger?.LogError($"[Strapi] Error while polling content for content type ID '{contentTypeId}': {ex.Message}", []);
            }
        }

        contentList = contentList
            .DistinctBy(content => (content.ContentTypeId, content.ContentId, content.Locale))
            .ToList();

        return new()
        {
            Result = contentList,
            FlyBird = contentList.Count > 0,
            Memory = new DateMemory
            {
                LastPollingTime = pollingTime
            }
        };
    }

    private RestRequest BuildBaseApiRequest(string contentTypeId, ContentFilters contentRequest)
    {
        var apiRequest = new RestRequest($"/{contentTypeId}");

        if (contentRequest.Language != null)
        {
            apiRequest.AddQueryParameter("locale", contentRequest.Language);
        }

        if (contentRequest.Status != null)
        {
            apiRequest.AddQueryParameter("status", contentRequest.Status);
        }

        QueryParameterBuilder.AddFieldFiltersIfAvailable(apiRequest, contentRequest.FieldNames, contentRequest.FieldValues);
        return apiRequest;
    }
}