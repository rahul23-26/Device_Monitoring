using System.Security.Cryptography;
using EdgeAI.Application.Abstractions;
using EdgeAI.Application.Audit;
using EdgeAI.Application.Common;
using EdgeAI.Application.SystemConfig;
using EdgeAI.Domain.Entities;
using EdgeAI.Domain.Enums;
using EdgeAI.Shared.Constants;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;

namespace EdgeAI.Application.Documents;

public sealed record DocumentDto(Guid Id, string EntityType, Guid EntityId, string FileName, string ContentType, long SizeBytes, string ChecksumSha256, string? Description, string UploadedByName, DateTimeOffset UploadedAt);

public sealed record DocumentContent(StoredObject Object, string FileName, string ContentType);

public interface IDocumentService
{
    Task<IReadOnlyList<DocumentDto>> ListAsync(string entityType, Guid entityId, CancellationToken ct);
    Task<DocumentDto> UploadAsync(string entityType, Guid entityId, string fileName, string? description, Stream content, long length, CancellationToken ct);
    Task<DocumentContent> OpenAsync(Guid id, CancellationToken ct);
    Task DeleteAsync(Guid id, CancellationToken ct);
}

public sealed class DocumentService(IEdgeAiDbContext db, IObjectStorage storage, ISystemConfigReader config, ICurrentActor actor, IAuditWriter audit, TimeProvider clock) : IDocumentService
{
    /// <summary>Entity type -> permissions to read and to change its files. The type names are those of the audit trail.</summary>
    private static readonly Dictionary<string, (string Read, string Manage)> Owners = new(StringComparer.Ordinal)
    {
        ["Model"] = (PermissionCodes.ModelsRead, PermissionCodes.ModelsManage),
        ["Device"] = (PermissionCodes.DevicesRead, PermissionCodes.DevicesManage),
        ["DeploymentCampaign"] = (PermissionCodes.DeploymentsRead, PermissionCodes.DeploymentsManage),
    };

    /// <summary>Allowed extension -> content type sent back, and the bytes such a file starts with (when it has a fixed start).</summary>
    private static readonly Dictionary<string, (string ContentType, byte[]? Start)> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = ("application/pdf", "%PDF-"u8.ToArray()),
        [".png"] = ("image/png", [0x89, 0x50, 0x4E, 0x47]),
        [".jpg"] = ("image/jpeg", [0xFF, 0xD8, 0xFF]),
        [".jpeg"] = ("image/jpeg", [0xFF, 0xD8, 0xFF]),
        [".docx"] = ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", [0x50, 0x4B, 0x03, 0x04]),
        [".xlsx"] = ("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", [0x50, 0x4B, 0x03, 0x04]),
        [".csv"] = ("text/csv", null),
        [".txt"] = ("text/plain", null),
        [".md"] = ("text/markdown", null),
    };

    public async Task<IReadOnlyList<DocumentDto>> ListAsync(string entityType, Guid entityId, CancellationToken ct)
    {
        await EnsureAccessAsync(entityType, entityId, manage: false, ct);
        return await Project(db.Documents.AsNoTracking().Where(d => d.EntityType == entityType && d.EntityId == entityId).OrderByDescending(d => d.UploadedAt)).ToListAsync(ct);
    }

    public async Task<DocumentDto> UploadAsync(string entityType, Guid entityId, string fileName, string? description, Stream content, long length, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        await EnsureAccessAsync(entityType, entityId, manage: true, ct);
        var name = Path.GetFileName((fileName ?? string.Empty).Replace('\\', '/')).Trim();
        if (name.Length is 0 or > 255 || name.Any(char.IsControl) || !Types.TryGetValue(Path.GetExtension(name), out var type))
        {
            throw Invalid("file", "Allowed files: " + string.Join(", ", Types.Keys) + ".");
        }

        var limit = Math.Clamp(await config.GetIntAsync(SystemConfigKeys.UploadMaxDocumentSizeMb, 20, ct), 1, 100) * 1024L * 1024;
        if (length is <= 0 || length > limit)
        {
            throw Invalid("file", $"The file must have between 1 byte and {limit / 1024 / 1024} MB.");
        }

        using var buffer = new MemoryStream((int)length);
        await content.CopyToAsync(buffer, ct);
        var bytes = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
        if (buffer.Length > limit || (type.Start is { } start && !bytes.Span.StartsWith(start)))
        {
            throw Invalid("file", "The content does not match the file type.");
        }

        var document = new Document
        {
            EntityType = entityType, EntityId = entityId, FileName = name, ContentType = type.ContentType, SizeBytes = buffer.Length,
            ChecksumSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes.Span)), ObjectKey = string.Empty,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim() is { Length: > 512 } d ? d[..512] : description.Trim(),
            UploadedBy = actor.RequiredUserId, UploadedAt = clock.GetUtcNow(),
        };
        document.ObjectKey = $"documents/{document.Id:N}";
        buffer.Position = 0;
        await storage.PutAsync(document.ObjectKey, buffer, type.ContentType, ct);
        db.Documents.Add(document);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(new AuditEntry("document.upload", entityType, entityId, AuditOutcome.Success, new { document.Id, document.FileName, document.SizeBytes, Sha256 = document.ChecksumSha256 }), ct);
        return await Project(db.Documents.AsNoTracking().Where(x => x.Id == document.Id)).SingleAsync(ct);
    }

    public async Task<DocumentContent> OpenAsync(Guid id, CancellationToken ct)
    {
        var document = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Document", id);
        await EnsureAccessAsync(document.EntityType, document.EntityId, manage: false, ct);
        return new DocumentContent(await storage.GetAsync(document.ObjectKey, ct), document.FileName, document.ContentType);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var document = await db.Documents.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Document", id);
        await EnsureAccessAsync(document.EntityType, document.EntityId, manage: true, ct);
        db.Documents.Remove(document);
        await db.SaveChangesAsync(ct);
        await storage.DeleteAsync(document.ObjectKey, ct);
        await audit.WriteAsync(new AuditEntry("document.delete", document.EntityType, document.EntityId, AuditOutcome.Success, new { document.Id, document.FileName }), ct);
    }

    /// <summary>The owner is looked up through the filtered sets, so files of another organisation are "not found".</summary>
    private async Task EnsureAccessAsync(string entityType, Guid entityId, bool manage, CancellationToken ct)
    {
        if (!Owners.TryGetValue(entityType, out var permissions))
        {
            throw Invalid("entityType", "Use " + string.Join(", ", Owners.Keys) + ".");
        }

        if (!actor.HasPermission(manage ? permissions.Manage : permissions.Read))
        {
            throw new ForbiddenException("You may not " + (manage ? "change" : "see") + " files of this record.");
        }

        var exists = entityType switch
        {
            "Model" => await db.Models.AnyAsync(m => m.Id == entityId, ct),
            "Device" => await db.Devices.AnyAsync(d => d.Id == entityId, ct),
            _ => await db.DeploymentCampaigns.AnyAsync(c => c.Id == entityId, ct),
        };
        if (!exists)
        {
            throw new NotFoundException(entityType, entityId);
        }
    }

    private static ValidationException Invalid(string field, string message) => new([new ValidationFailure(field, message)]);

    private static IQueryable<DocumentDto> Project(IQueryable<Document> q) => q.Select(d => new DocumentDto(d.Id, d.EntityType, d.EntityId, d.FileName, d.ContentType, d.SizeBytes, d.ChecksumSha256, d.Description, d.UploadedByUser.FullName, d.UploadedAt));
}
