using BlobDock.Api.Contracts;
using BlobDock.Api.Errors;
using BlobDock.Api.Links;
using BlobDock.Api.Security;
using BlobDock.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BlobDock.Api.Controllers;

[ApiController]
[RequireApiKey]
[Route("api/files")]
public sealed class FilesController(
    BlobDockDbContext db,
    LinkSigner signer,
    IOptionsMonitor<SigningOptions> signing,
    TimeProvider time) : ControllerBase
{
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<FileResponse>> Get(Guid id, CancellationToken ct)
    {
        var file = await FindAsync(id, ct);
        if (file is null)
        {
            return FileNotFound();
        }

        return new FileResponse(file.Id, file.FileName, file.ContentType, file.Size, file.Sha256, file.CreatedAt, file.ThumbnailStatus);
    }

    [HttpPost("{id:guid}/links")]
    public async Task<ActionResult<LinkResponse>> CreateLink(Guid id, CreateLinkRequest request, CancellationToken ct)
    {
        var options = signing.CurrentValue;
        var lifetime = request.ExpiresInSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : options.DefaultLifetime;
        if (lifetime <= TimeSpan.Zero || lifetime > options.MaxLifetime)
        {
            ModelState.AddModelError(nameof(request.ExpiresInSeconds),
                $"The link must expire within 1 to {(int)options.MaxLifetime.TotalSeconds} seconds.");
        }

        var variant = FileVariant.Original;
        if (request.Variant is not null && !LinkSigner.TryParseVariant(request.Variant, out variant))
        {
            ModelState.AddModelError(nameof(request.Variant), "The variant must be \"original\" or \"thumbnail\".");
        }

        if (!ModelState.IsValid)
        {
            return ValidationProblem(ModelState);
        }

        var file = await FindAsync(id, ct);
        if (file is null)
        {
            return FileNotFound();
        }

        if (variant == FileVariant.Thumbnail && file.ThumbnailStatus != ThumbnailStatus.Ready)
        {
            return Problems.Result(HttpContext, StatusCodes.Status409Conflict, "The thumbnail is not ready.",
                $"The thumbnail status is {file.ThumbnailStatus}.");
        }

        var expiresAt = time.GetUtcNow() + lifetime;
        var url = $"{Request.Scheme}://{Request.Host}{Request.PathBase}/d/{file.Id}?{signer.CreateQuery(file.Id, variant, expiresAt)}";
        return new LinkResponse(url, DateTimeOffset.FromUnixTimeSeconds(expiresAt.ToUnixTimeSeconds()));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var deleted = await db.Files
            .Where(f => f.Id == id && f.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.DeletedAt, now), ct);

        return deleted == 1 ? NoContent() : FileNotFound();
    }

    private Task<StoredFile?> FindAsync(Guid id, CancellationToken ct) =>
        db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id && f.DeletedAt == null, ct);

    private ObjectResult FileNotFound() =>
        Problems.Result(HttpContext, StatusCodes.Status404NotFound, "File not found.");
}
