using System.IO;
using System.Text.Json;

namespace Lacr;

internal sealed class CommunityHttpException(int status) : IOException
{
    internal int Status { get; } = status;
}

internal enum CommunityFailure
{
    Empty, Html, Format, TooLarge, ReadFailed, Redirect, NameResolution, Navigation
}

// Keep diagnostics limited to a known category. An exception from the browser
// may contain the request URL or a fragment of the private response.
internal sealed class CommunityResponseException(CommunityFailure failure) : IOException
{
    internal CommunityFailure Failure { get; } = failure;
}

internal static class CommunityResponse
{
    internal const int MaxBytes = 768 * 1024;

    internal static async Task<JsonElement> ReadWebReply(int status,string? contentType,
        Func<Task<Stream?>> open,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(status!=200)throw StatusError(status);
        var media=contentType?.Split(';',2)[0].Trim();
        try
        {
            using var stream=await open();
            ct.ThrowIfCancellationRequested();
            if(stream==null)throw new CommunityResponseException(CommunityFailure.Empty);
            // Some services label valid JSON as text/plain. Inspect the actual
            // document before classifying an HTML sign-in or error page.
            var result=await Read(stream,ct);
            if(result.ValueKind!=JsonValueKind.Object)
                throw new CommunityResponseException(CommunityFailure.Format);
            return result;
        }
        catch(JsonException)
        {
            bool html=string.Equals(media,"text/html",StringComparison.OrdinalIgnoreCase)||
                string.Equals(media,"application/xhtml+xml",StringComparison.OrdinalIgnoreCase);
            throw new CommunityResponseException(html?CommunityFailure.Html:CommunityFailure.Format);
        }
        catch(CommunityResponseException){throw;}
        catch(InvalidDataException){throw new CommunityResponseException(CommunityFailure.TooLarge);}
        catch(OperationCanceledException)when(!ct.IsCancellationRequested){throw new TimeoutException();}
        catch(Exception ex)when(ex is IOException or System.Runtime.InteropServices.COMException or
            InvalidOperationException or NotSupportedException)
        {
            throw new CommunityResponseException(CommunityFailure.ReadFailed);
        }
    }

    internal static IOException StatusError(int status)=>status is >=100 and <=599?
        new CommunityHttpException(status):new CommunityResponseException(CommunityFailure.Navigation);

    internal static async Task<JsonElement> Read(Stream? stream, CancellationToken ct)
    {
        if(stream == null)throw new InvalidDataException();
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while((n = await stream.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
        {
            if(body.Length + n > MaxBytes)throw new InvalidDataException();
            body.Write(buffer, 0, n);
        }
        ct.ThrowIfCancellationRequested();
        var json = body.GetBuffer().AsMemory(0, (int)body.Length);
        if(json.Span.StartsWith("\uFEFF"u8))json = json[3..];
        int first=json.Span.IndexOfAnyExcept(" \r\n\t"u8);
        if(first<0)
            throw new CommunityResponseException(CommunityFailure.Empty);
        if(json.Span[first]=='<')
            throw new CommunityResponseException(CommunityFailure.Html);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        return doc.RootElement.Clone();
    }
}
