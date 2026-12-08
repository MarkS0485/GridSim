# 9. Uploads and imports

A service that solves its users' own networks accepts their files. GridSim's readers are built for untrusted input: they
check what they read and refuse what they cannot read with a message that names the problem. This chapter shows the host
side: size limits, memory-only parsing, deadlines, validation and storage, for MATPOWER, PSS/E RAW and CGMES.

## Worked example

`POST /api/cases` takes a multipart upload in the field `file` and answers the case's id, size and identity:

```text
curl -F "file=@data/matpower/lib/case14.m" http://127.0.0.1:5581/api/cases
```

```json
{
  "case": "9b8626e4ff5f26df428c1caf4bb5ca5b468c2f9233ad2661e17053b0f09c0929",
  "buses": 14,
  "branches": 20,
  "caseSha256": "9b8626e4ff5f26df428c1caf4bb5ca5b468c2f9233ad2661e17053b0f09c0929"
}
```

The id is the SHA-256 of the file's bytes, which is also how `gridsim rpc` identifies a file case (`case_sha256`), so the
same file has the same identity on both integration paths. `POST /api/pf` with `{"case":"9b8626e4..."}` then solves it;
the sample checks that an uploaded `case14.m` solves to the same result hash as the built-in case14
(`Uploaded_matpower_file_solves_to_the_same_bits_as_the_built_in_case`).

## The importer

```csharp
public async Task<LoadedCase> ImportAsync(string tenant, IFormFile file, CancellationToken cancellation)
{
    long limit = options.Value.MaxUploadBytes;
    if (file.Length > limit) throw new UploadTooLargeException(limit);
    string extension = Path.GetExtension(file.FileName).ToLowerInvariant();
    if (!Extensions.Contains(extension))
        throw new InvalidDataException($"Unsupported case file type '{extension}'; send one of: {string.Join(", ", Extensions)}.");

    byte[] bytes;
    using (var buffer = new MemoryStream())
    {
        await file.CopyToAsync(buffer, cancellation).ConfigureAwait(false);
        if (buffer.Length > limit) throw new UploadTooLargeException(limit);
        bytes = buffer.ToArray();
    }

    // The identity of a file case: the SHA-256 of its bytes (the rule gridsim rpc uses for case_sha256).
    string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
    if (library.Find(tenant, sha) is { } known) return known;

    // The readers are synchronous and do not take a token, so the deadline bounds the wait; a parse that outlives it
    // finishes on its pool thread and is dropped.
    string name = "upload-" + sha[..12];
    GridModel model = await Task.Run(() => Parse(extension, bytes, name), cancellation)
        .WaitAsync(options.Value.ParseTimeout, cancellation).ConfigureAwait(false);

    IReadOnlyList<GridDiagnostic> errors = model.Validate().Where(d => d.Severity == ValidationSeverity.Error).ToArray();
    if (errors.Count > 0)
        throw new InvalidDataException("The case is not valid: " + string.Join(" ", errors.Select(d => d.Message)));
    return library.AddUpload(tenant, model, sha, new UploadedFile(extension, bytes));
```

Each step does one job:

1. **Size before reading.** `IFormFile.Length` is checked against `MaxUploadBytes` (16 MiB by default) before the body is
   read, and the copy is checked again, so a lying length cannot get past it. Kestrel's own
   `MaxRequestBodySize` (30 MB by default) is the outer bound; set it to match.
2. **The type from an allow-list.** Only `.m`, `.raw` and `.zip`. The client's file name is used for nothing else.
3. **Memory, not disk.** The bytes are parsed from memory. No upload is written to the server's disk, so no client-chosen
   name becomes a path and nothing is left behind.
4. **A deadline on the parse.** The readers are synchronous and take no token, so the host bounds the wait with
   `WaitAsync(ParseTimeout)`; a parse that outlives it finishes on its pool thread and is dropped (504).
5. **Validation.** `GridModel.Validate()` after the parse; any `Error` diagnostic refuses the case (400) with the
   diagnostics' messages.
6. **Storage by content.** The model is cached by its hash, per tenant (chapter 13).

The parsers per type:

```csharp
public static GridModel Parse(string extension, byte[] bytes, string name) => extension switch
{
    ".m" => MatpowerParser.Parse(Encoding.UTF8.GetString(bytes), name),
    ".raw" => PsseRawParser.Parse(Encoding.UTF8.GetString(bytes), name),
    ".zip" => ParseCgmes(bytes, name),
    _ => throw new InvalidDataException($"Unsupported case file type '{extension}'."),
};

private static GridModel ParseCgmes(byte[] bytes, string name)
{
    using var zip = new MemoryStream(bytes, writable: false);
    CgmesArchive archive = CgmesArchiveReader.Read(zip);
    CimNetwork network = CimImporter.Parse(archive.Entries.Select(e => e.Text));
    return CimGridModelBridge.ToGridModel(network, name: name);
```

## What the readers refuse

- **MATPOWER** (`MatpowerParser`): no `mpc.bus` matrix, a bus type other than 1 to 4, no reference bus, a non-finite or
  non-positive `baseMVA`, a negative `mBase`; raw ohm and kW feeders are converted to per unit and MW, and one that
  still looks raw after conversion is refused.
- **PSS/E RAW** (`PsseRawParser`): revisions 30 to 36; malformed records are refused naming the record. A switched shunt
  block may list at most `PsseRawParser.MaxShuntBlockSteps` (1,000) steps.
- **CGMES** (`CgmesArchiveReader`): an entry path that is rooted, has a drive or a `..` segment (path traversal), two
  entries with one path, two documents of one profile, a document with a DTD, XML that is not well formed, an entry that
  expands past 256 MiB, an archive of more than 10,000 entries or one that expands past 512 MiB (zip bombs). One level
  of nested zip is read.

Each refusal is an `InvalidDataException` (or a reader-specific exception) whose message names the problem, answered as
a 400 problem:

```text
curl -F "file=@broken.m" http://127.0.0.1:5581/api/cases
```

The sample tests a truncated MATPOWER file and a file of the wrong type
(`Unreadable_uploads_are_refused_with_a_problem`), and that no refusal's detail contains a server path. An upload over the
limit answers 413 (`An_upload_over_the_size_limit_is_413`).

## Storage

The sample keeps uploads in memory, bounded by `MaxCachedUploads`, and drops older ones when full (a client then uploads
again; the id does not change). A production host stores the bytes in its own store keyed by the same SHA-256 and
re-parses on a cache miss: the hash makes the store content-addressed, so two tenants' identical files are one object
while each tenant's index stays its own. Keep the original bytes, not only the model: the bytes are what the case hash
names, what the out-of-process path loads (chapter 19) and what a reproduction years later starts from (chapter 11).

## Pitfalls

- **Writing the upload to disk under its own name.** That is the classic path-traversal hole. Parse from memory, or write
  under the hash into a folder you own.
- **Parsing in the request thread with no deadline.** The 9,241-bus PEGASE MATPOWER file parses in 230 ms on the
  benchmark machine (chapter 12); a hostile file is built to take longer.
- **Trusting the extension for content.** The extension picks the reader; the reader decides whether the content is a
  case.

## Limits

- The readers do not observe a cancellation token: a parse past its deadline keeps its pool thread until it ends.

## See also

- [User manual ch. 2, Loading networks](<../manual/0002 Loading networks.md>)
- [Technical ch. 10, File and wire formats](<../technical/0010 File and wire formats.md>)
- [Technical ch. 32, CIM and CGMES import and export](<../technical/0032 CIM and CGMES import and export.md>)
