using FluentAssertions;
using HttpWorker.Jobs;
using HttpWorker.Options;
using HttpWorker.Security;
using Fulow.Application.Connectors;
using Fulow.Application.Interfaces.Secrets;
using Milvasoft.Fulow.Sdk.Worker.Abstractions;
using Milvasoft.Fulow.Sdk.Worker.Exceptions;
using Moq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ConnectorTests;

/// <summary>
/// The built-in connectors through the job of the HTTP worker, against a local server that stands in for the service.
/// </summary>
[Trait("Application Unit Tests", "Connector actions through the HTTP worker.")]
public sealed class ConnectorWorkerTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly List<(string Method, string Path, Dictionary<string, string> Headers, string Body)> _requests = [];
    private readonly Queue<(int Status, string Body)> _answers = new();
    private readonly List<string> _logs = [];
    private readonly string _url;

    public ConnectorWorkerTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }

        _listener.Prefixes.Add(_url + "/");
        _listener.Start();
        _ = ServeAsync();
    }

    public void Dispose() => _listener.Close();

    public static TheoryData<string, string, string, string, string, string> Actions => new()
    {
        { "slack", "sendMessage", """{"channel":"#ops","text":"hi"}""", "POST /chat.postMessage", "Bearer token-value", """{"channel":"#ops","text":"hi"}""" },
        { "slack", "updateMessage", """{"channel":"C1","ts":"1.2","text":"new"}""", "POST /chat.update", "Bearer token-value", """{"channel":"C1","ts":"1.2","text":"new"}""" },
        { "telegram", "sendMessage", """{"chatId":42,"text":"hi"}""", "POST /bottoken-value/sendMessage", null, """{"chat_id":42,"text":"hi"}""" },
        { "google-chat", "sendMessage", """{"text":"hi"}""", "POST /hook", null, """{"text":"hi"}""" },
        { "github", "createIssue", """{"owner":"o","repo":"r","title":"t","labels":["a"]}""", "POST /repos/o/r/issues", "Bearer token-value", """{"title":"t","labels":["a"]}""" },
        { "github", "runWorkflow", """{"owner":"o","repo":"r","workflow":"ci.yml","ref":"main"}""", "POST /repos/o/r/actions/workflows/ci.yml/dispatches", "Bearer token-value", """{"ref":"main"}""" },
        { "github", "getIssue", """{"owner":"o","repo":"r","number":7}""", "GET /repos/o/r/issues/7", "Bearer token-value", "" },
        { "jira", "createIssue", """{"project":"OPS","issueType":"Bug","summary":"s"}""", "POST /rest/api/2/issue", "Basic bWVAZXhhbXBsZS5jb206dG9rZW4tdmFsdWU=", """{"fields":{"project":{"key":"OPS"},"issuetype":{"name":"Bug"},"summary":"s"}}""" },
        { "jira", "addComment", """{"issue":"OPS-1","body":"b"}""", "POST /rest/api/2/issue/OPS-1/comment", "Basic bWVAZXhhbXBsZS5jb206dG9rZW4tdmFsdWU=", """{"body":"b"}""" },
        { "google-sheets", "appendRows", """{"spreadsheetId":"abc","range":"Sheet1!A:C","values":[[1,"x"]]}""", "POST /v4/spreadsheets/abc/values/Sheet1%21A%3AC:append?valueInputOption=USER_ENTERED", "Bearer fresh", """{"values":[[1,"x"]]}""" },
        { "google-sheets", "readRange", """{"spreadsheetId":"abc","range":"A1:B2"}""", "GET /v4/spreadsheets/abc/values/A1%3AB2", "Bearer fresh", "" },
        { "webhook", "post", """{"body":{"any":[1]}}""", "POST /", null, """{"any":[1]}""" },
        { "hubspot", "createContact", """{"properties":{"email":"a@b.c"}}""", "POST /crm/v3/objects/contacts", "Bearer token-value", """{"properties":{"email":"a@b.c"}}""" },
        { "hubspot", "updateContact", """{"id":"7","properties":{"phone":"1"}}""", "PATCH /crm/v3/objects/contacts/7", "Bearer token-value", """{"properties":{"phone":"1"}}""" },
        { "hubspot", "searchContacts", """{"limit":5}""", "POST /crm/v3/objects/contacts/search", "Bearer token-value", """{"limit":5,"sorts":[{"propertyName":"createdate","direction":"DESCENDING"}]}""" },
        { "airtable", "createRecord", """{"baseId":"app1","table":"My table","fields":{"Name":"Ada"},"typecast":true}""", "POST /v0/app1/My%20table", "Bearer token-value", """{"fields":{"Name":"Ada"},"typecast":true}""" },
        { "airtable", "listRecords", """{"baseId":"app1","table":"T","pageSize":10}""", "GET /v0/app1/T?pageSize=10", "Bearer token-value", "" },
        { "trello", "createCard", """{"listId":"l1","name":"n"}""", "POST /1/cards?key=value&token=token-value", null, """{"idList":"l1","name":"n"}""" },
        { "trello", "listCards", """{"listId":"l1"}""", "GET /1/lists/l1/cards?key=value&token=token-value", null, "" },
        { "azure-devops", "createWorkItem", """{"project":"My Shop","type":"User Story","title":"t","tags":"a; b"}""", "POST /value/My%20Shop/_apis/wit/workitems/$User%20Story?api-version=7.1", "Basic OnRva2VuLXZhbHVl", """[{"op":"add","path":"/fields/System.Title","value":"t"},{"op":"add","path":"/fields/System.Tags","value":"a; b"}]""" },
        { "azure-devops", "addComment", """{"project":"p","id":7,"text":"hi"}""", "POST /value/p/_apis/wit/workItems/7/comments?api-version=7.1-preview.4", "Basic OnRva2VuLXZhbHVl", """{"text":"hi"}""" },
        { "azure-devops", "runPipeline", """{"project":"p","pipelineId":3,"branch":"refs/heads/main"}""", "POST /value/p/_apis/pipelines/3/runs?api-version=7.1", "Basic OnRva2VuLXZhbHVl", """{"resources":{"repositories":{"self":{"refName":"refs/heads/main"}}}}""" },
        { "gitlab", "createIssue", """{"project":"group/shop","title":"t"}""", "POST /api/v4/projects/group%2Fshop/issues", "Bearer token-value", """{"title":"t"}""" },
        { "gitlab", "listMergeRequests", """{"project":"7","state":"opened","limit":5}""", "GET /api/v4/projects/7/merge_requests?state=opened&per_page=5", "Bearer token-value", "" },
        { "google-drive", "createFolder", """{"folder":"root","name":"n"}""", "POST /drive/v3/files?fields=id%2Cname%2CmimeType%2CwebViewLink&supportsAllDrives=true", "Bearer token-value", """{"name":"n","mimeType":"application/vnd.google-apps.folder","parents":["root"]}""" },
        { "todoist", "createTask", """{"content":"Buy milk","due":"tomorrow"}""", "POST /api/v1/tasks", "Bearer token-value", """{"content":"Buy milk","due_string":"tomorrow"}""" },
        { "todoist", "findTasks", """{"filter":"today | overdue"}""", "GET /api/v1/tasks/filter?query=today%20%7C%20overdue", "Bearer token-value", "" },
        { "todoist", "completeTask", """{"id":"9"}""", "POST /api/v1/tasks/9/close", "Bearer token-value", "" },
        { "youtube", "listVideos", """{"playlistId":"UU1","limit":5}""", "GET /youtube/v3/playlistItems?part=snippet%2CcontentDetails&playlistId=UU1&maxResults=5&key=token-value", null, "" },
        { "outlook", "sendMessage", """{"to":"a@b.c","subject":"s","body":"b"}""", "POST /v1.0/me/sendMail", "Bearer token-value", """{"message":{"subject":"s","body":{"content":"b"},"toRecipients":[{"emailAddress":{"address":"a@b.c"}}]}}""" },
        { "onedrive", "createFolder", """{"folder":"root","name":"n"}""", "POST /v1.0/me/drive/items/root/children", "Bearer token-value", """{"name":"n","folder":{},"@microsoft.graph.conflictBehavior":"rename"}""" },
        { "onedrive", "createLink", """{"id":"1","type":"view"}""", "POST /v1.0/me/drive/items/1/createLink", "Bearer token-value", """{"type":"view"}""" },
        { "gmail", "sendMessage", """{"raw":"VG86IGFAYi5jb20NCg0KSGk="}""", "POST /gmail/v1/users/me/messages/send", "Bearer token-value", """{"raw":"VG86IGFAYi5jb20NCg0KSGk="}""" },
        { "gmail", "listMessages", """{"query":"is:unread from:shop","maxResults":5}""", "GET /gmail/v1/users/me/messages?q=is%3Aunread%20from%3Ashop&maxResults=5", "Bearer token-value", "" },
        { "gmail", "getMessage", """{"id":"m1","format":"metadata"}""", "GET /gmail/v1/users/me/messages/m1?format=metadata", "Bearer token-value", "" },
        { "google-calendar", "listEvents", """{"calendarId":"primary","timeMin":"2026-01-01T00:00:00Z"}""", "GET /calendar/v3/calendars/primary/events?timeMin=2026-01-01T00%3A00%3A00Z&singleEvents=true&orderBy=startTime", "Bearer token-value", "" },
        { "google-calendar", "createEvent", """{"calendarId":"a@b.com","summary":"Demo","start":"2026-01-31T09:00:00+03:00","end":"2026-01-31T10:00:00+03:00","attendees":[{"email":"c@d.com"}]}""", "POST /calendar/v3/calendars/a%40b.com/events", "Bearer token-value", """{"summary":"Demo","start":{"dateTime":"2026-01-31T09:00:00+03:00"},"end":{"dateTime":"2026-01-31T10:00:00+03:00"},"attendees":[{"email":"c@d.com"}]}""" },
        { "whatsapp", "sendText", """{"to":"905551112233","text":"Merhaba"}""", "POST /v21.0/value/messages", "Bearer token-value", """{"messaging_product":"whatsapp","recipient_type":"individual","to":"905551112233","type":"text","text":{"body":"Merhaba"}}""" },
        { "whatsapp", "sendTemplate", """{"to":"905551112233","template":"reminder","language":"tr"}""", "POST /v21.0/value/messages", "Bearer token-value", """{"messaging_product":"whatsapp","recipient_type":"individual","to":"905551112233","type":"template","template":{"name":"reminder","language":{"code":"tr"}}}""" },
        { "instagram", "listMedia", """{"accountId":"178","limit":10}""", "GET /v21.0/178/media?limit=10", "Bearer token-value", "" },
        { "instagram", "listComments", """{"mediaId":"179","fields":"id,text,username"}""", "GET /v21.0/179/comments?fields=id%2Ctext%2Cusername", "Bearer token-value", "" },
        { "instagram", "replyToComment", """{"commentId":"180","message":"Teşekkürler!"}""", "POST /v21.0/180/replies", "Bearer token-value", """{"message":"Teşekkürler!"}""" },
        { "discord", "sendMessage", """{"content":"Deploy done","username":"Fulow"}""", "POST /hook", null, """{"content":"Deploy done","username":"Fulow"}""" },
        { "notion", "createPage", """{"parent":{"database_id":"db1"},"properties":{"Name":{"title":[{"text":{"content":"Hi"}}]}}}""", "POST /v1/pages", "Bearer token-value", """{"parent":{"database_id":"db1"},"properties":{"Name":{"title":[{"text":{"content":"Hi"}}]}}}""" },
        { "stripe", "listCharges", """{"customer":"cus_1","limit":3,"createdAfter":1700000000}""", "GET /v1/charges?customer=cus_1&limit=3&created%5Bgt%5D=1700000000", "Bearer token-value", "" },
        { "stripe", "createCustomer", """{"email":"a@b.com","name":"Ada"}""", "POST /v1/customers", "Bearer token-value", "email=a%40b.com&name=Ada" },
        { "crewhall", "createCard", """{"boardId":"b1","columnId":"c1","title":"Fix","labels":["ops"]}""", "POST /api/v1/boards/b1/cards", "Bearer token-value", """{"columnId":"c1","title":"Fix","labels":["ops"]}""" },
        { "crewhall", "addTableRow", """{"tableId":"t1","values":{"f1":"Ada","f2":3}}""", "POST /api/v1/tables/t1/rows", "Bearer token-value", """{"values":{"f1":"Ada","f2":3}}""" },
        { "crewhall", "listTableRows", """{"tableId":"t1","limit":50}""", "GET /api/v1/tables/t1/rows?limit=50", "Bearer token-value", "" },
        { "crewhall", "createEvent", """{"calendarId":"k1","title":"Demo","start":"2026-01-31T09:00:00+03:00","end":"2026-01-31T10:00:00+03:00","attendeeEmails":["c@d.com"]}""", "POST /api/v1/calendar/events", "Bearer token-value", """{"calendarId":"k1","title":"Demo","start":"2026-01-31T09:00:00+03:00","end":"2026-01-31T10:00:00+03:00","attendees":{"emails":["c@d.com"]}}""" },
        { "crewhall", "createContact", """{"displayName":"Ada","emails":[{"type":"work","value":"a@b.com"}]}""", "POST /api/v1/contacts", "Bearer token-value", """{"displayName":"Ada","emails":[{"type":"work","value":"a@b.com"}]}""" }
    };

    [Fact]
    public async Task Notion_ShouldSendItsVersionHeader()
    {
        await RunAsync("notion", "createPage", """{"parent":{"page_id":"p1"},"properties":{}}""");

        _requests[^1].Headers.GetValueOrDefault("Notion-Version").Should().Be("2022-06-28");
    }

    [Fact]
    public async Task Shopify_ShouldSendTheTokenAndTheVariables()
    {
        _answers.Enqueue((200, """{"data":{"customerCreate":{"customer":{"id":"gid://shopify/Customer/1"},"userErrors":[]}}}"""));

        await RunAsync("shopify", "createCustomer", """{"email":"a@b.c","tags":["new"]}""");

        _requests[^1].Path.Should().Be("/admin/api/2026-10/graphql.json");
        _requests[^1].Headers.GetValueOrDefault("X-Shopify-Access-Token").Should().Be("token-value");
        JsonNode.Parse(_requests[^1].Body)!["variables"]!.ToJsonString().Should().Be("""{"input":{"email":"a@b.c","tags":["new"]}}""");
    }

    [Fact]
    public async Task Linear_ShouldSendTheKeyWithoutBearer()
    {
        _answers.Enqueue((200, """{"errors":null,"data":{"issueCreate":{"success":true}}}"""));

        await RunAsync("linear", "createIssue", """{"teamId":"t1","title":"x"}""");

        _requests[^1].Path.Should().Be("/graphql");
        _requests[^1].Headers.GetValueOrDefault("Authorization").Should().Be("token-value");
        JsonNode.Parse(_requests[^1].Body)!["variables"]!.ToJsonString().Should().Be("""{"input":{"teamId":"t1","title":"x"}}""");
    }

    [Fact]
    public async Task AzureDevOps_ShouldSendAJsonPatch()
    {
        await RunAsync("azure-devops", "updateWorkItem", """{"project":"p","id":7,"state":"Closed"}""");

        _requests[^1].Method.Should().Be("PATCH");
        _requests[^1].Headers.GetValueOrDefault("Content-Type").Should().StartWith("application/json-patch+json");
        _requests[^1].Body.Should().Be("""[{"op":"add","path":"/fields/System.State","value":"Closed"}]""");
    }

    [Fact]
    public async Task OneDrive_ShouldWriteTheTextAsItIs()
    {
        await RunAsync("onedrive", "writeTextFile", """{"folder":"root","name":"a b.csv","content":"x;y\n1;\"2\""}""");

        _requests[^1].Method.Should().Be("PUT");
        _requests[^1].Path.Should().Be("/v1.0/me/drive/items/root:/a%20b.csv:/content");
        _requests[^1].Headers.GetValueOrDefault("Content-Type").Should().StartWith("text/plain");
        _requests[^1].Body.Should().Be("x;y\n1;\"2\"");
    }

    [Fact]
    public async Task Crewhall_ShouldSendAClientMessageId()
    {
        await RunAsync("crewhall", "sendMessage", """{"conversationId":"c1","text":"Deploy done"}""");

        _requests[^1].Path.Should().Be("/api/v1/chat/conversations/c1/messages");
        var body = JsonNode.Parse(_requests[^1].Body)!.AsObject();
        body["text"]!.GetValue<string>().Should().Be("Deploy done");
        Guid.TryParse(body["clientMsgId"]!.GetValue<string>(), out _).Should().BeTrue();
    }

    [Fact]
    public async Task Supabase_ShouldSendTheKeyAndTheRows()
    {
        await RunAsync("supabase", "insertRows", """{"table":"orders","rows":[{"id":1},{"id":2}],"select":"id"}""");

        _requests[^1].Method.Should().Be("POST");
        _requests[^1].Path.Should().Be("/rest/v1/orders?select=id");
        _requests[^1].Headers.GetValueOrDefault("apikey").Should().Be("key-value");
        _requests[^1].Headers.GetValueOrDefault("Prefer").Should().Be("return=representation");
        JsonNode.Parse(_requests[^1].Body)!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task Supabase_ShouldFilterUpdates()
    {
        await RunAsync("supabase", "updateRows", """{"table":"orders","filter":"(id.eq.5,status.eq.open)","values":{"status":"done"}}""");

        _requests[^1].Method.Should().Be("PATCH");
        Uri.UnescapeDataString(_requests[^1].Path).Should().Be("/rest/v1/orders?and=(id.eq.5,status.eq.open)");
        _requests[^1].Body.Should().Be("""{"status":"done"}""");
    }

    [Fact]
    public async Task Firestore_ShouldWriteToTheDocumentOfTheProject()
    {
        await RunAsync("firestore", "setDocument", """{"collection":"users","documentId":"ada","fields":{"name":{"stringValue":"Ada"}}}""");

        _requests[^1].Method.Should().Be("PATCH");
        Uri.UnescapeDataString(_requests[^1].Path).Should().Be("/v1/projects/value/databases/(default)/documents/users/ada");
        _requests[^1].Headers.GetValueOrDefault("Authorization").Should().Be("Bearer token-value");
        JsonNode.Parse(_requests[^1].Body)!["fields"]!["name"]!["stringValue"]!.GetValue<string>().Should().Be("Ada");
    }

    [Fact]
    public async Task Stripe_ShouldSendTheIdempotencyKeyOnlyWhenGiven()
    {
        await RunAsync("stripe", "createCustomer", """{"email":"a@b.com","idempotencyKey":"run-1"}""");
        await RunAsync("stripe", "createCustomer", """{"email":"a@b.com"}""");

        _requests[0].Headers.GetValueOrDefault("Idempotency-Key").Should().Be("run-1");
        _requests[0].Body.Should().Be("email=a%40b.com", "the key is a header, not a field");
        _requests[1].Headers.Should().NotContainKey("Idempotency-Key");
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Action_ShouldSendTheRequest(string key, string action, string input, string request, string authorization, string body)
    {
        if (key == "google-sheets")
            _answers.Enqueue((200, """{"access_token":"fresh"}"""));

        _answers.Enqueue((200, """{"ok":true,"id":"1"}"""));

        JsonNode.Parse(await RunAsync(key, action, input))!["id"]!.GetValue<string>().Should().Be("1", "the result is the response");

        var sent = _requests[^1];

        $"{sent.Method} {sent.Path}".Should().Be(request);
        sent.Headers.GetValueOrDefault("Authorization").Should().Be(authorization);
        sent.Body.Should().Be(body);

        if (key == "google-sheets")
            _requests[0].Body.Should().Be("grant_type=refresh_token&client_id=client&client_secret=clientsecret-value&refresh_token=refreshtoken-value");

        _logs.Should().NotContain(l => l.Contains("-value", StringComparison.Ordinal), "secrets are not logged");
    }

    [Fact]
    public async Task Teams_ShouldSendACard()
    {
        _answers.Enqueue((202, ""));

        await RunAsync("teams", "sendMessage", """{"text":"hi"}""");

        _requests[^1].Path.Should().Be("/hook");

        var card = JsonNode.Parse(_requests[^1].Body)!["attachments"]![0]!["content"]!["body"]!.AsArray();

        card[^1]!["text"]!.GetValue<string>().Should().Be("hi");
    }

    [Theory]
    [InlineData("slack", "sendMessage", """{"channel":"c","text":"t"}""", 200, """{"ok":false,"error":"channel_not_found"}""", true, "channel_not_found")]
    [InlineData("slack", "sendMessage", """{"channel":"c","text":"t"}""", 200, """{"ok":false,"error":"ratelimited"}""", false, "ratelimited")]
    [InlineData("telegram", "sendMessage", """{"chatId":1,"text":"t"}""", 400, """{"ok":false,"error_code":400,"description":"chat not found"}""", true, "chat not found")]
    [InlineData("github", "getIssue", """{"owner":"o","repo":"r","number":1}""", 404, """{"message":"Not Found"}""", true, "Not Found")]
    [InlineData("github", "createIssue", """{"owner":"o","repo":"r","title":"t"}""", 409, """{"message":"Conflict here"}""", true, "Conflict here")]
    [InlineData("github", "createIssue", """{"owner":"o","repo":"r","title":"t"}""", 500, "{}", false, "500")]
    [InlineData("jira", "getIssue", """{"issue":"A-1"}""", 400, """{"errorMessages":["No such issue"]}""", true, "No such issue")]
    [InlineData("webhook", "post", """{"body":{}}""", 302, "", false, "302")]
    [InlineData("whatsapp", "sendText", """{"to":"1","text":"t"}""", 400, """{"error":{"message":"Recipient not in allowed list","code":131030}}""", true, "Recipient not in allowed list")]
    [InlineData("whatsapp", "sendText", """{"to":"1","text":"t"}""", 400, """{"error":{"message":"Rate limit hit","code":130429}}""", false, "Rate limit hit")]
    [InlineData("instagram", "listComments", """{"mediaId":"1"}""", 400, """{"error":{"message":"Application request limit reached","code":4}}""", false, "Application request limit reached")]
    [InlineData("instagram", "replyToComment", """{"commentId":"1","message":"m"}""", 403, """{"error":{"message":"Permissions error","code":10}}""", true, "Permissions error")]
    [InlineData("gmail", "listMessages", """{}""", 401, """{"error":{"code":401,"message":"Invalid Credentials"}}""", true, "Invalid Credentials")]
    [InlineData("stripe", "createCustomer", """{"email":"x"}""", 402, """{"error":{"message":"Your card was declined."}}""", true, "Your card was declined.")]
    [InlineData("stripe", "listCharges", """{}""", 401, """{"error":{"message":"Invalid API Key provided"}}""", true, "Invalid API Key provided")]
    [InlineData("notion", "createPage", """{"parent":{},"properties":{}}""", 400, """{"object":"error","message":"body failed validation"}""", true, "body failed validation")]
    [InlineData("hubspot", "createContact", """{"properties":{}}""", 409, """{"status":"error","message":"Contact already exists","category":"CONFLICT"}""", true, "Contact already exists")]
    [InlineData("airtable", "listRecords", """{"baseId":"b","table":"t"}""", 403, """{"error":{"type":"INVALID_PERMISSIONS","message":"Invalid permissions"}}""", true, "Invalid permissions")]
    [InlineData("airtable", "listRecords", """{"baseId":"b","table":"t"}""", 404, """{"error":"NOT_FOUND"}""", true, "NOT_FOUND")]
    [InlineData("shopify", "listOrders", """{"limit":1}""", 200, """{"errors":[{"message":"Throttled","extensions":{"code":"THROTTLED"}}]}""", false, "Throttled")]
    [InlineData("shopify", "listOrders", """{"limit":1}""", 200, """{"errors":[{"message":"Access denied for orders field."}]}""", true, "Access denied for orders field.")]
    [InlineData("shopify", "createCustomer", """{"email":"x"}""", 200, """{"data":{"customerCreate":{"customer":null,"userErrors":[{"field":["email"],"message":"Email is invalid"}]}}}""", true, "Email is invalid")]
    [InlineData("linear", "listIssues", """{"limit":1}""", 400, """{"errors":[{"message":"Rate limit exceeded","extensions":{"code":"RATELIMITED"}}]}""", false, "Rate limit exceeded")]
    [InlineData("linear", "createIssue", """{"teamId":"t","title":"x"}""", 200, """{"errors":[{"message":"Entity not found: Team"}]}""", true, "Entity not found: Team")]
    [InlineData("azure-devops", "getWorkItem", """{"project":"p","id":7}""", 404, """{"message":"TF401232: Work item 7 does not exist"}""", true, "TF401232: Work item 7 does not exist")]
    [InlineData("gitlab", "listIssues", """{"project":"p"}""", 404, """{"message":"404 Project Not Found"}""", true, "404 Project Not Found")]
    [InlineData("todoist", "createTask", """{"content":"c"}""", 400, """{"error":"Invalid argument value","error_code":20}""", true, "Invalid argument value")]
    [InlineData("trello", "createCard", """{"listId":"l","name":"n"}""", 400, "invalid id", true, "invalid id")]
    [InlineData("outlook", "sendMessage", """{"to":"a","subject":"s","body":"b"}""", 403, """{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}""", true, "Access is denied.")]
    [InlineData("discord", "sendMessage", """{"content":"c"}""", 404, """{"message":"Unknown Webhook","code":10015}""", true, "Unknown Webhook")]
    public async Task Error_ShouldBeMapped(string key, string action, string input, int status, string body, bool permanent, string message)
    {
        for (var i = 0; i < 6; i++)
            _answers.Enqueue((status, body));

        var act = () => RunAsync(key, action, input, withRetry: false);

        if (permanent)
            (await act.Should().ThrowAsync<PermanentJobException>()).WithMessage($"*{message}*");
        else
            (await act.Should().ThrowAsync<HttpRequestException>()).WithMessage($"*{message}*");

        _requests.Should().HaveCount(1, "redirects are not followed");
    }

    [Theory]
    [InlineData("createIssue", """{"owner":"o","repo":"r","title":"t"}""", 503, 2)]
    [InlineData("createIssue", """{"owner":"o","repo":"r","title":"t"}""", 500, 1)]
    [InlineData("getIssue", """{"owner":"o","repo":"r","number":1}""", 500, 2)]
    public async Task Retry_ShouldNotRepeatWhatMayHaveHappened(string action, string input, int status, int requests)
    {
        _answers.Enqueue((status, "{}"));
        _answers.Enqueue((200, "{}"));

        var act = () => RunAsync("github", action, input);

        if (requests == 1)
            await act.Should().ThrowAsync<HttpRequestException>();
        else
            await act.Should().NotThrowAsync();

        _requests.Should().HaveCount(requests);
    }

    [Fact]
    public async Task PlainHttpJob_ShouldBeUnchanged()
    {
        _answers.Enqueue((200, """{"a":1}"""));

        var result = await ExecuteAsync(JsonSerializer.Serialize(new { url = $"{_url}/x?key=visible" }));

        JsonNode.Parse(result)!["statusCode"]!.GetValue<int>().Should().Be(200);
        JsonNode.Parse(result)!["body"]!.GetValue<string>().Should().Be("""{"a":1}""");
        // Query values are not logged (MLV-WRK-03), the key is
        _logs.Should().Contain(l => l.Contains("key=***", StringComparison.Ordinal)).And.NotContain(l => l.Contains("visible", StringComparison.Ordinal));
    }

    private Task<string> RunAsync(string key, string action, string input, bool withRetry = true)
    {
        var connector = BuiltInConnectors.Find(key);
        var connection = ConnectorRequestBuilderTests.Connection(connector, connector.Auth[0], _url);

        if (key == "jira")
            connection.Settings["email"] = "me@example.com";

        if (key == "google-sheets")
            connection.Settings = new() { ["clientId"] = "client", ["tokenUrl"] = $"{_url}/token" };

        var data = ConnectorRequestBuilder.Build(connector, connector.Actions.Single(a => a.Name == action), connection.ToSettings(), JsonNode.Parse(input), withRetry);

        // As the resolver does.
        return ExecuteAsync(SecretReferences.Pattern.Replace(data, m => m.Groups["ref"].Value == "db:url" ? $"{_url}/hook" : m.Groups["ref"].Value["db:".Length..] + "-value"));
    }

    private Task<string> ExecuteAsync(string jobData)
    {
        // The fake API listens on localhost, which the worker refuses by default
        var options = Microsoft.Extensions.Options.Options.Create(new HttpWorkerOptions { Security = new() { BlockPrivateNetworks = false } });
        var factory = new Mock<IHttpClientFactory>();
        var context = new Mock<IJobContext>();

        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        context.Setup(c => c.GetRequiredData<HttpJobData>()).Returns(JsonSerializer.Deserialize<HttpJobData>(jobData, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }));
        context.Setup(c => c.LogInformation(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>())).Callback((string message, Dictionary<string, object> _) => _logs.Add(message));
        context.Setup(c => c.LogWarning(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>())).Callback((string message, Dictionary<string, object> _) => _logs.Add(message));

        return new HttpRequestSenderJob(factory.Object, new HttpTargetPolicy(options), options).ExecuteAsync(context.Object);
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync();

                _requests.Add((context.Request.HttpMethod, context.Request.RawUrl, context.Request.Headers.AllKeys.ToDictionary(k => k, k => context.Request.Headers[k]), body));

                var (status, answer) = _answers.Count > 0 ? _answers.Dequeue() : (200, "{}");

                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";

                if (status == 302)
                    context.Response.RedirectLocation = $"{_url}/elsewhere";

                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer));
                context.Response.Close();
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
        {
            // Closed.
        }
    }
}
