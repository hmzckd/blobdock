using System.Security.Cryptography;
using System.Text;
using BlobDock.Api.Errors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace BlobDock.Api.Security;

public sealed class RequireApiKeyAttribute() : TypeFilterAttribute(typeof(ApiKeyFilter));

public sealed class ApiKeyFilter(IOptions<ApiKeyOptions> options) : IAuthorizationFilter
{
    private readonly byte[] _expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(options.Value.Key));

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var provided = context.HttpContext.Request.Headers[ApiKeyOptions.HeaderName].ToString();
        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));

        if (provided.Length == 0 || !CryptographicOperations.FixedTimeEquals(providedHash, _expectedHash))
        {
            context.Result = Problems.Result(
                context.HttpContext,
                StatusCodes.Status401Unauthorized,
                "Missing or invalid API key.",
                $"Send the key in the {ApiKeyOptions.HeaderName} header.");
        }
    }
}
