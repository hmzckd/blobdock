using Microsoft.EntityFrameworkCore;

namespace BlobDock.Core.Data;

public sealed class BlobDockDbContext(DbContextOptions<BlobDockDbContext> options) : DbContext(options)
{
    public DbSet<Upload> Uploads => Set<Upload>();
    public DbSet<UploadPart> UploadParts => Set<UploadPart>();
    public DbSet<StoredFile> Files => Set<StoredFile>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Upload>(upload =>
        {
            upload.ToTable("uploads");
            upload.Property(u => u.FileName).HasMaxLength(255);
            upload.Property(u => u.ContentType).HasMaxLength(255);
            upload.Property(u => u.Status).HasConversion(new UpperSnakeCaseEnumConverter<UploadStatus>()).HasMaxLength(20);
            upload.Property(u => u.S3UploadId).HasColumnName("s3_upload_id");
            upload.HasIndex(u => u.FileId).IsUnique();
            upload.HasIndex(u => new { u.Status, u.ExpiresAt });
            upload.HasMany(u => u.Parts).WithOne().HasForeignKey(p => p.UploadId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UploadPart>(part =>
        {
            part.ToTable("upload_parts");
            part.HasKey(p => new { p.UploadId, p.PartNumber });
            part.Property(p => p.Sha256).HasColumnName("sha256").HasMaxLength(64);
            part.Property(p => p.ETag).HasColumnName("etag");
        });

        modelBuilder.Entity<StoredFile>(file =>
        {
            file.ToTable("files");
            file.Property(f => f.FileName).HasMaxLength(255);
            file.Property(f => f.ContentType).HasMaxLength(255);
            file.Property(f => f.Sha256).HasColumnName("sha256").HasMaxLength(64);
            file.Property(f => f.ThumbnailSha256).HasColumnName("thumbnail_sha256").HasMaxLength(64);
            file.Property(f => f.ThumbnailStatus).HasConversion(new UpperSnakeCaseEnumConverter<ThumbnailStatus>()).HasMaxLength(20);
        });
    }
}
