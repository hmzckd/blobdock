using BlobDock.Api.Security;
using Microsoft.AspNetCore.Mvc;

namespace BlobDock.Api.Controllers;

[ApiController]
[RequireApiKey]
[Route("api/info")]
public sealed class InfoController : ControllerBase
{
    [HttpGet]
    public ActionResult<InfoResponse> Get() => new InfoResponse("BlobDock", "1.0");
}

public sealed record InfoResponse(string Service, string Version);
