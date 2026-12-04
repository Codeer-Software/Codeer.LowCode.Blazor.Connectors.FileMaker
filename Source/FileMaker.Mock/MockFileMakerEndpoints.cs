using Microsoft.AspNetCore.Http.Features;
using System.Text;

namespace FileMaker.Mock
{
    /// <summary>モックの OData の入口 (/fmi/odata/v4/...) を結び付ける。</summary>
    public static class MockFileMakerEndpoints
    {
        public static IEndpointRouteBuilder MapMockFileMaker(this IEndpointRouteBuilder app, MockFileMaker mock)
        {
            async Task Handle(HttpContext context)
            {
                var request = await ToMockRequestAsync(context);
                MockResponse response;
                try
                {
                    response = await mock.HandleAsync(request, context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    return;
                }
                if (response.Abort)
                {
                    context.Abort();
                    return;
                }
                context.Response.StatusCode = response.Status;
                foreach (var header in response.Headers) context.Response.Headers[header.Key] = header.Value;
                if (response.BodyBytes != null)
                {
                    context.Response.ContentType = response.ContentType;
                    await context.Response.Body.WriteAsync(response.BodyBytes);
                }
                else if (response.Body != null)
                {
                    context.Response.ContentType = response.ContentType + "; charset=utf-8";
                    await context.Response.WriteAsync(response.Body, Encoding.UTF8);
                }
            }

            app.Map(MockFileMaker.BasePath, Handle);
            app.Map(MockFileMaker.BasePath + "/{**path}", Handle);
            return app;
        }

        static async Task<MockRequest> ToMockRequestAsync(HttpContext context)
        {
            var http = context.Request;
            //Path はデコード済み (%2F だけはそのまま)。セグメントに切ってから %2F を戻す
            var path = http.Path.Value ?? string.Empty;
            var rest = path.Length >= MockFileMaker.BasePath.Length ? path[MockFileMaker.BasePath.Length..] : string.Empty;
            var segments = rest.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(e => e.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase)).ToList();
            var query = http.Query.SelectMany(e => e.Value.Select(v => new KeyValuePair<string, string>(e.Key, v ?? string.Empty))).ToList();

            string body;
            using (var reader = new StreamReader(http.Body, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync();
            }
            var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
            if (string.IsNullOrEmpty(rawTarget) || !rawTarget.StartsWith('/')) rawTarget = http.PathBase + http.Path.ToUriComponent() + http.QueryString;

            return new MockRequest
            {
                Method = http.Method,
                Segments = segments,
                Query = query,
                PathAndQuery = rawTarget,
                Body = body.Length == 0 ? null : body,
                Authorization = http.Headers.Authorization.ToString(),
                Prefer = http.Headers["Prefer"].Count == 0 ? null : http.Headers["Prefer"].ToString(),
                IfMatch = http.Headers.IfMatch.Count == 0 ? null : http.Headers.IfMatch.ToString(),
                Accept = http.Headers.Accept.Count == 0 ? null : http.Headers.Accept.ToString(),
                ContentType = string.IsNullOrEmpty(http.ContentType) ? null : http.ContentType,
                BaseUrl = $"{http.Scheme}://{http.Host}{http.PathBase}",
            };
        }
    }
}
