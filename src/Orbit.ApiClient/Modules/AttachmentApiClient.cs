using Orbit.ApiClient.Http;
using Orbit.Application;
using Orbit.Application.Dtos;

namespace Orbit.ApiClient.Modules;

/// <summary>
/// HTTP twin of the server-side <c>AttachmentService</c>. Uploads are multipart with the file under the
/// <c>file</c> field and the link ids in the query string, exactly as the controller declares them.
/// </summary>
public sealed class AttachmentApiClient(OrbitHttpClient api) : IAttachmentService
{
    private const string Root = "api/attachments";

    public Task<IReadOnlyList<AttachmentDto>> ListForAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, CancellationToken ct = default)
        => api.GetAsync<IReadOnlyList<AttachmentDto>>(
            api.UrlWith(Root, ("leadId", leadId), ("accountId", accountId), ("contactId", contactId),
                ("opportunityId", opportunityId)), ct);

    public Task<AttachmentDto> UploadAsync(Guid? leadId, Guid? accountId, Guid? contactId,
        Guid? opportunityId, string fileName, string contentType, Stream content, CancellationToken ct = default)
    {
        var url = api.UrlWith(Root, ("leadId", leadId), ("accountId", accountId), ("contactId", contactId),
            ("opportunityId", opportunityId));

        return api.PostContentAsync<AttachmentDto>(url, BuildForm(fileName, contentType, content), ct);
    }

    public async Task<(AttachmentDto Meta, Stream Content)> OpenAsync(Guid id, CancellationToken ct = default)
    {
        var url = $"{Root}/{id}/content";
        var file = await api.OpenStreamAsync(url, ct);

        // The API exposes no single-attachment metadata route, so the download headers describe the file.
        var meta = new AttachmentDto(id, file.FileName ?? id.ToString("N"), file.ContentType ?? "application/octet-stream",
            file.SizeBytes ?? 0L, null, null, null, null, default, null, url);

        return (meta, file.Content);
    }

    public Task DeleteAsync(Guid id, CancellationToken ct = default)
        => api.DeleteAsync($"{Root}/{id}", ct);

    private static MultipartFormDataContent BuildForm(string fileName, string contentType, Stream content)
    {
        var file = new StreamContent(content);
        file.Headers.TryAddWithoutValidation("Content-Type",
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        var form = new MultipartFormDataContent
        {
            { file, "file", string.IsNullOrWhiteSpace(fileName) ? "file" : fileName }
        };

        return form;
    }
}
