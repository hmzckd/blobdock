# Glossary

| Term | Meaning in BlobDock |
| --- | --- |
| **Blob** | The raw bytes of a file, without any meaning attached. |
| **Object storage** | A store that keeps blobs under a key, like `files/0193...`, instead of in folders on a disk. Amazon S3 is the best known one. |
| **S3 API** | The HTTP API that Amazon S3 offers. Many other stores speak it too, so the same client code works against all of them. |
| **RustFS** | An open source object store that speaks the S3 API. BlobDock runs it locally in Docker. |
| **Bucket** | A named container of objects in object storage. BlobDock uses one bucket, `blobdock`. |
| **Object key** | The name of one object inside a bucket. |
| **Metadata** | Facts about a file: its name, size, hash and state. BlobDock keeps metadata in PostgreSQL and the bytes in object storage. |
| **Controller** | A class that groups related HTTP endpoints in ASP.NET Core. Each public method with an `[HttpGet]`-style attribute is one endpoint. |
| **Health check** | An endpoint (`/health`) that says whether the service and the systems it depends on are working. |
