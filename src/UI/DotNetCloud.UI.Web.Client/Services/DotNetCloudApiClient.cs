using System.Net.Http.Json;
using System.Text.Json;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.DTOs.Media;
using DotNetCloud.Core.DTOs.Search;

namespace DotNetCloud.UI.Web.Client.Services;

/// <summary>
/// HTTP client for communicating with the DotNetCloud REST API.
/// Used by InteractiveAuto components that may run in WebAssembly.
/// </summary>
public sealed class DotNetCloudApiClient
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public DotNetCloudApiClient(HttpClient http)
    {
        _http = http;
    }

    // -----------------------------------------------------------------------
    // Users
    // -----------------------------------------------------------------------

    /// <summary>
    /// Lists users with optional pagination and filtering.
    /// </summary>
    public async Task<PaginatedResult<UserDto>> ListUsersAsync(
        int page = 1,
        int pageSize = 25,
        string? search = null,
        bool? isActive = null,
        CancellationToken ct = default)
    {
        var query = $"api/v1/core/users?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(search))
            query += $"&search={Uri.EscapeDataString(search)}";
        if (isActive.HasValue)
            query += $"&isActive={isActive.Value}";

        var response = await _http.GetAsync(query, ct);
        response.EnsureSuccessStatusCode();

        var json = await response.Content.ReadAsStringAsync(ct);
        return ParseUsersListResponse(json, page, pageSize);
    }

    private static PaginatedResult<UserDto> ParseUsersListResponse(string json, int fallbackPage, int fallbackPageSize)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        if (!TryGetPropertyIgnoreCase(root, "data", out var dataElement))
        {
            return new PaginatedResult<UserDto>();
        }

        JsonElement? paginationElement = null;

        if (TryGetPropertyIgnoreCase(root, "pagination", out var rootPagination) && rootPagination.ValueKind == JsonValueKind.Object)
        {
            paginationElement = rootPagination;
        }

        // Handle nested envelopes: { success, data: { success, data, pagination } }
        if (dataElement.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(dataElement, "data", out var nestedData))
        {
            if (TryGetPropertyIgnoreCase(dataElement, "pagination", out var nestedPagination) && nestedPagination.ValueKind == JsonValueKind.Object)
            {
                paginationElement = nestedPagination;
            }

            dataElement = nestedData;
        }

        // Shape A: data is an array of users
        if (dataElement.ValueKind == JsonValueKind.Array)
        {
            var users = JsonSerializer.Deserialize<IReadOnlyList<UserDto>>(dataElement.GetRawText(), JsonOptions) ?? [];
            return new PaginatedResult<UserDto>
            {
                Items = users,
                Page = TryGetInt(paginationElement, "page") ?? fallbackPage,
                PageSize = TryGetInt(paginationElement, "pageSize") ?? fallbackPageSize,
                TotalCount = TryGetInt(paginationElement, "totalCount") ?? users.Count,
            };
        }

        // Shape B: data is PaginatedResult<UserDto>-like object
        if (dataElement.ValueKind == JsonValueKind.Object)
        {
            if (TryGetPropertyIgnoreCase(dataElement, "items", out var itemsElement) && itemsElement.ValueKind == JsonValueKind.Array)
            {
                var users = JsonSerializer.Deserialize<IReadOnlyList<UserDto>>(itemsElement.GetRawText(), JsonOptions) ?? [];
                var totalCount = TryGetInt(dataElement, "totalCount")
                                 ?? TryGetInt(paginationElement, "totalCount")
                                 ?? users.Count;
                var parsedPage = TryGetInt(dataElement, "page")
                                 ?? TryGetInt(paginationElement, "page")
                                 ?? fallbackPage;
                var parsedPageSize = TryGetInt(dataElement, "pageSize")
                                     ?? TryGetInt(paginationElement, "pageSize")
                                     ?? fallbackPageSize;

                return new PaginatedResult<UserDto>
                {
                    Items = users,
                    TotalCount = totalCount,
                    Page = parsedPage,
                    PageSize = parsedPageSize,
                };
            }
        }

        return new PaginatedResult<UserDto>();
    }

    private static int? TryGetInt(JsonElement? element, string propertyName)
    {
        if (element is null || element.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!TryGetPropertyIgnoreCase(element.Value, propertyName, out var valueElement))
        {
            return null;
        }

        if (valueElement.ValueKind == JsonValueKind.Number && valueElement.TryGetInt32(out var intValue))
        {
            return intValue;
        }

        return null;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            value = default;
            return false;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Gets a user by ID.
    /// </summary>
    public async Task<UserDto?> GetUserAsync(Guid userId, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<UserDto>>($"api/v1/core/users/{userId}", ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Updates a user profile.
    /// </summary>
    public async Task<UserDto?> UpdateUserAsync(Guid userId, UpdateUserDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync($"api/v1/core/users/{userId}", dto, ct);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new ApiException(ExtractApiErrorMessage(body)
                ?? $"Request failed with status {(int)response.StatusCode}.");
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<UserDto>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Creates a new user via admin registration.
    /// Returns (success, userId) tuple.
    /// </summary>
    public async Task<(bool Success, string? ErrorMessage)> CreateUserAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/core/auth/register", request, ct);
        if (response.IsSuccessStatusCode)
        {
            return (true, null);
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        // Try to extract a meaningful error message from the API response body
        var message = ExtractApiErrorMessage(body);
        return (false, message ?? body);
    }

    /// <summary>
    /// Extracts the human-readable error message from a standard DotNetCloud error envelope
    /// (<c>{ "error": { "message": "..." } }</c>), or <see langword="null"/> when the body
    /// isn't in that shape.
    /// </summary>
    private static string? ExtractApiErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var message = doc.RootElement.GetProperty("error").GetProperty("message").GetString();
            return string.IsNullOrWhiteSpace(message) ? null : message;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Deletes a user.
    /// </summary>
    public async Task<bool> DeleteUserAsync(Guid userId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/users/{userId}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Disables a user.
    /// </summary>
    public async Task<bool> DisableUserAsync(Guid userId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/core/users/{userId}/disable", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Enables a user.
    /// </summary>
    public async Task<bool> EnableUserAsync(Guid userId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/core/users/{userId}/enable", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Admin password reset.
    /// </summary>
    public async Task<bool> AdminResetPasswordAsync(Guid userId, string newPassword, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/users/{userId}/reset-password",
            new AdminResetPasswordRequest { NewPassword = newPassword },
            ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Sets the system roles for a user (replaces all existing roles).
    /// </summary>
    public async Task<IReadOnlyList<string>?> SetUserRolesAsync(Guid userId, List<string> roles, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/core/users/{userId}/roles",
            new { roles }, ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<UserRolesResponse>>(ct);
        return envelope?.Data?.Roles ?? new List<string>();
    }

    /// <summary>
    /// Removes a single system role from a user.
    /// </summary>
    public async Task<bool> RemoveUserRoleAsync(Guid userId, string roleName, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/users/{userId}/roles/{Uri.EscapeDataString(roleName)}", ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Modules
    // -----------------------------------------------------------------------

    /// <summary>
    /// Lists all installed modules.
    /// </summary>
    public async Task<IReadOnlyList<ModuleDto>> ListModulesAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<ModuleDto>>>("api/v1/core/admin/modules", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Gets a specific module by ID (admin only).
    /// </summary>
    public async Task<ModuleDto?> GetModuleAsync(string moduleId, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ModuleDto>>(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}", ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Checks whether a module is installed and available. Accessible by any authenticated user.
    /// </summary>
    public async Task<bool> IsModuleAvailableAsync(string moduleId, CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ModuleAvailabilityDto>>(
                $"api/v1/core/modules/{Uri.EscapeDataString(moduleId)}/available", ct);
            return envelope?.Data?.Installed ?? false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Starts a module.
    /// </summary>
    public async Task<bool> StartModuleAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/start", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Stops a module.
    /// </summary>
    public async Task<bool> StopModuleAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/stop", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Restarts a module.
    /// </summary>
    public async Task<bool> RestartModuleAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/restart", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Gets the isolated data store of a module (admin only).</summary>
    public async Task<ModuleDataStoreDto?> GetModuleDataStoreAsync(string moduleId, CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ModuleDataStoreDto>>(
                $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/datastore", ct);
            return envelope?.Data;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Provisions (or repairs) a module's isolated data store (admin only).</summary>
    public async Task<ModuleDataStoreOperationResultDto?> ProvisionModuleDataStoreAsync(
        string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/datastore/provision", null, ct);
        return await ReadDataStoreResultAsync(response, ct);
    }

    /// <summary>Rotates a module's database principal password (admin only).</summary>
    public async Task<ModuleDataStoreOperationResultDto?> RotateModuleDataStoreCredentialsAsync(
        string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/datastore/rotate", null, ct);
        return await ReadDataStoreResultAsync(response, ct);
    }

    /// <summary>Drops a module's isolated schema and principal (admin only, irreversible).</summary>
    public async Task<ModuleDataStoreOperationResultDto?> DestroyModuleDataStoreAsync(
        string moduleId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/datastore", ct);
        return await ReadDataStoreResultAsync(response, ct);
    }

    private async Task<ModuleDataStoreOperationResultDto?> ReadDataStoreResultAsync(
        HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            if (response.IsSuccessStatusCode)
            {
                var ok = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleDataStoreOperationResultDto>>(JsonOptions, ct);
                return ok?.Data;
            }

            var failure = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleDataStoreOperationResultDto>>(JsonOptions, ct);
            return failure?.Data ?? new ModuleDataStoreOperationResultDto
            {
                Success = false,
                Error = failure?.Error?.Message ?? $"Request failed with status {(int)response.StatusCode}.",
            };
        }
        catch
        {
            return new ModuleDataStoreOperationResultDto
            {
                Success = false,
                Error = "The server returned an unreadable response.",
            };
        }
    }

    /// <summary>Gets a module's quota override and the effective limits (admin only).</summary>
    public async Task<ModuleQuotaDto?> GetModuleQuotaAsync(string moduleId, CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ModuleQuotaDto>>(
                $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/quota", ct);
            return envelope?.Data;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Stores a module quota override (admin only). Null/zero clears a dimension.</summary>
    public async Task<ModuleQuotaDto?> UpdateModuleQuotaAsync(
        string moduleId, UpdateModuleQuotaDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/quota", dto, ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleQuotaDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Lists a module's key/value settings (admin only). Secret values are masked.</summary>
    public async Task<IReadOnlyList<ModuleSettingDto>> ListModuleSettingsAsync(
        string moduleId, CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<List<ModuleSettingDto>>>(
                $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/settings", ct);
            return envelope?.Data ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Creates or updates one module setting (admin only).</summary>
    public async Task<ModuleSettingDto?> SetModuleSettingAsync(
        string moduleId, string key, UpsertModuleSettingDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/settings/{Uri.EscapeDataString(key)}",
            dto, ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleSettingDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Deletes one module setting (admin only).</summary>
    public async Task<bool> DeleteModuleSettingAsync(
        string moduleId, string key, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/settings/{Uri.EscapeDataString(key)}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Grants a capability to a module (admin only). Store-tier modules are never auto-granted.</summary>
    public async Task<bool> GrantModuleCapabilityAsync(
        string moduleId, string capabilityName, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/capabilities/{Uri.EscapeDataString(capabilityName)}/grant",
            content: null,
            ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Revokes a capability from a module (admin only).</summary>
    public async Task<bool> RevokeModuleCapabilityAsync(
        string moduleId, string capabilityName, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/capabilities/{Uri.EscapeDataString(capabilityName)}",
            ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Rejects a capability the module's manifest requests (admin only).</summary>
    /// <remarks>
    /// Rejection is a stored decision: it stops the capability from being enforced, and prevents the
    /// next start-up reconciliation from raising the same request as pending again.
    /// </remarks>
    public async Task<bool> RejectModuleCapabilityAsync(
        string moduleId, string capabilityName, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/capabilities/{Uri.EscapeDataString(capabilityName)}/reject",
            content: null,
            ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Gets a module's launch-credential lifecycle record (admin only).</summary>
    public async Task<ModuleCredentialDto?> GetModuleCredentialAsync(string moduleId, CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ModuleCredentialDto>>(
                $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/credential", ct);
            return envelope?.Data;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Rotates a module's launch credential, restarting it when running (admin only).</summary>
    public async Task<ModuleCredentialDto?> RotateModuleCredentialAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/credential/rotate", null, ct);
        return await ReadCredentialAsync(response, ct);
    }

    /// <summary>Revokes a module's launch credential (admin only).</summary>
    public async Task<ModuleCredentialDto?> RevokeModuleCredentialAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/credential/revoke", null, ct);
        return await ReadCredentialAsync(response, ct);
    }

    private static async Task<ModuleCredentialDto?> ReadCredentialAsync(
        HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleCredentialDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Uninstalls a module, optionally destroying its data and removing its files (admin only).</summary>
    public async Task<ModuleUninstallResultDto?> UninstallModuleAsync(
        string moduleId, bool destroyData, bool removeFiles = true, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/uninstall",
            new UninstallModuleDto { DestroyData = destroyData, RemoveFiles = removeFiles },
            ct);

        try
        {
            var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleUninstallResultDto>>(JsonOptions, ct);
            if (envelope?.Data is not null)
            {
                return envelope.Data;
            }

            if (envelope?.Error?.Message is { } message)
            {
                return new ModuleUninstallResultDto { Success = false, ModuleId = moduleId, Error = message };
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Lists data stores retained as orphaned after "uninstall, keep data" (admin only).</summary>
    public async Task<IReadOnlyList<ModuleDataStoreDto>> ListOrphanedDataStoresAsync(CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<ModuleDataStoreDto>>>(
                "api/v1/core/admin/datastores/orphaned", ct);
            return envelope?.Data ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Lists the packages available from the configured module store source (admin only).</summary>
    public async Task<IReadOnlyList<ModuleStorePackageDto>> ListStorePackagesAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<ModuleStorePackageDto>>>(
            "api/v1/core/admin/modules/store", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Lists installed store packages whose catalogue status changed after installation (admin only).
    /// </summary>
    public async Task<IReadOnlyList<ModuleRevocationWarningDto>> ListRevocationWarningsAsync(
        CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<ModuleRevocationWarningDto>>>(
                "api/v1/core/admin/modules/store/revocations", ct);
            return envelope?.Data ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Verifies an uploaded package and returns its review without installing it (admin only).</summary>
    public async Task<ModulePackageReviewDto?> InspectModulePackageAsync(
        Stream packageStream, string fileName, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        using var streamContent = new StreamContent(packageStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Add(streamContent, "file", fileName);

        var response = await _http.PostAsync("api/v1/core/admin/modules/install/inspect", content, ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModulePackageReviewDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Installs an uploaded package after its capabilities were reviewed (admin only).</summary>
    public async Task<ModuleInstallResultDto?> InstallModulePackageAsync(
        Stream packageStream, string fileName, InstallModulePackageDto dto, CancellationToken ct = default)
    {
        using var content = new MultipartFormDataContent();
        using var streamContent = new StreamContent(packageStream);
        streamContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Add(streamContent, "file", fileName);

        if (!string.IsNullOrWhiteSpace(dto.ExpectedSha256))
        {
            content.Add(new StringContent(dto.ExpectedSha256), "expectedSha256");
        }

        foreach (var capability in dto.AcknowledgedCapabilities)
        {
            content.Add(new StringContent(capability), "acknowledgedCapabilities");
        }

        foreach (var scope in dto.AcknowledgedScopes)
        {
            content.Add(new StringContent(scope), "acknowledgedScopes");
        }

        content.Add(new StringContent(dto.AllowUnverified ? "true" : "false"), "allowUnverified");
        content.Add(new StringContent(dto.StartAfterInstall ? "true" : "false"), "startAfterInstall");

        var response = await _http.PostAsync("api/v1/core/admin/modules/install", content, ct);
        return await ReadInstallResultAsync(response, ct);
    }

    /// <summary>Restores the previous version retained by the last install (admin only).</summary>
    public async Task<ModuleInstallResultDto?> RollbackModuleAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/rollback", null, ct);
        return await ReadInstallResultAsync(response, ct);
    }

    /// <summary>
    /// Fetches a package the store lists and returns its review without installing it (admin only).
    /// </summary>
    /// <remarks>
    /// A failed fetch keeps the server's reason (for example "the module store cache directory is not
    /// writable"), so the page can show it rather than a generic error.
    /// </remarks>
    public async Task<ModuleStoreInspectResult> InspectStorePackageAsync(
        string moduleId, string? version, CancellationToken ct = default)
    {
        var url = $"api/v1/core/admin/modules/store/{Uri.EscapeDataString(moduleId)}/inspect";
        if (!string.IsNullOrWhiteSpace(version))
        {
            url += $"?version={Uri.EscapeDataString(version)}";
        }

        var response = await _http.PostAsync(url, null, ct);
        if (!response.IsSuccessStatusCode)
        {
            return new ModuleStoreInspectResult(null, await ReadErrorMessageAsync(response, ct));
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModulePackageReviewDto>>(JsonOptions, ct);
        if (envelope?.Data is null)
        {
            return new ModuleStoreInspectResult(
                null, envelope?.Error?.Message ?? "The server returned no package review.");
        }

        return new ModuleStoreInspectResult(envelope.Data, null);
    }

    /// <summary>
    /// Reads the error message out of a failed API response, falling back to the status code.
    /// </summary>
    private static async Task<string> ReadErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<JsonElement>>(JsonOptions, ct);
            if (envelope?.Error?.Message is { Length: > 0 } message)
            {
                return message;
            }
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Not an envelope (an HTML error page, a proxy response): report the status instead.
        }

        return $"The request failed with status {(int)response.StatusCode}.";
    }

    /// <summary>
    /// Installs a package the store lists, after its review was approved (admin only).
    /// </summary>
    public async Task<ModuleInstallResultDto?> InstallStorePackageAsync(
        string moduleId, InstallStorePackageDto dto, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/admin/modules/store/{Uri.EscapeDataString(moduleId)}/install", dto, JsonOptions, ct);
        return await ReadInstallResultAsync(response, ct);
    }

    private static async Task<ModuleInstallResultDto?> ReadInstallResultAsync(
        HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ModuleInstallResultDto>>(JsonOptions, ct);
            if (envelope?.Data is not null)
            {
                return envelope.Data;
            }

            if (envelope?.Error?.Message is { } message)
            {
                return new ModuleInstallResultDto { Success = false, Error = message };
            }

            return new ModuleInstallResultDto
            {
                Success = false,
                Error = $"Request failed with status {(int)response.StatusCode}.",
            };
        }
        catch
        {
            return new ModuleInstallResultDto
            {
                Success = false,
                Error = "The server returned an unreadable response.",
            };
        }
    }

    // -----------------------------------------------------------------------
    // Consent ("Connected apps") and account erasure
    // -----------------------------------------------------------------------

    /// <summary>Lists the modules the signed-in user has approved.</summary>
    public async Task<IReadOnlyList<ConnectedAppDto>> GetConnectedAppsAsync(CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<ConnectedAppDto>>>(
                "api/v1/core/account/consents", ct);
            return envelope?.Data ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Revokes every scope the signed-in user granted to one module.</summary>
    public async Task<bool> RevokeConsentAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync(
            $"api/v1/core/account/consents/{Uri.EscapeDataString(moduleId)}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Approves the scopes a module asked the user for through its in-app consent prompt.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="scopes">The scopes shown in the prompt.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> when the grant was recorded.</returns>
    public async Task<bool> GrantModuleConsentAsync(
        string moduleId,
        IReadOnlyList<string> scopes,
        CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/account/consents/{Uri.EscapeDataString(moduleId)}",
            new GrantModuleConsentRequest(scopes),
            ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Gets the consent overview for a module (admin only).</summary>
    public async Task<ModuleConsentOverviewDto?> GetModuleConsentAsync(string moduleId, CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ModuleConsentOverviewDto>>(
                $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/consent", ct);
            return envelope?.Data;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Revokes one user's consent for a module (admin only).</summary>
    public async Task<bool> RevokeModuleConsentForUserAsync(string moduleId, Guid userId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync(
            $"api/v1/core/admin/modules/{Uri.EscapeDataString(moduleId)}/consent/{userId}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>Lists account-erasure requests (admin only).</summary>
    public async Task<IReadOnlyList<UserErasureRequestDto>> ListErasureRequestsAsync(
        bool includeCompleted = false,
        CancellationToken ct = default)
    {
        try
        {
            var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<UserErasureRequestDto>>>(
                $"api/v1/core/admin/erasure?includeCompleted={includeCompleted.ToString().ToLowerInvariant()}", ct);
            return envelope?.Data ?? [];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Force-completes an outstanding erasure request (admin only).</summary>
    public async Task<bool> OverrideErasureAsync(Guid requestId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/core/admin/erasure/{requestId}/override", null, ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Settings
    // -----------------------------------------------------------------------

    /// <summary>
    /// Lists all system settings.
    /// </summary>
    public async Task<IReadOnlyList<SystemSettingDto>> ListSettingsAsync(string? module = null, CancellationToken ct = default)
    {
        var url = "api/v1/core/admin/settings";
        if (!string.IsNullOrWhiteSpace(module))
            url += $"?module={Uri.EscapeDataString(module)}";
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<SystemSettingDto>>>(url, ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Gets a specific setting.
    /// </summary>
    public async Task<SystemSettingDto?> GetSettingAsync(string module, string key, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<SystemSettingDto>>(
            $"api/v1/core/admin/settings/{Uri.EscapeDataString(module)}/{Uri.EscapeDataString(key)}", ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Creates or updates a setting.
    /// </summary>
    public async Task<bool> UpsertSettingAsync(string module, string key, UpsertSystemSettingDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/core/admin/settings/{Uri.EscapeDataString(module)}/{Uri.EscapeDataString(key)}",
            dto, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Deletes a setting.
    /// </summary>
    public async Task<bool> DeleteSettingAsync(string module, string key, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync(
            $"api/v1/core/admin/settings/{Uri.EscapeDataString(module)}/{Uri.EscapeDataString(key)}", ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Admin email notifications
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the effective administrator email notification settings (never includes the SMTP password).
    /// </summary>
    public async Task<AdminEmailSettingsDto?> GetAdminEmailSettingsAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<AdminEmailSettingsDto>>(
            "api/v1/core/admin/email-notifications", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Saves the administrator email notification settings. Returns the saved settings on success,
    /// or the server error message on failure.
    /// </summary>
    public async Task<(AdminEmailSettingsDto? Data, string? Error)> UpdateAdminEmailSettingsAsync(
        AdminEmailSettingsUpdateDto dto,
        CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            "api/v1/core/admin/email-notifications", dto, JsonOptions, ct);
        var envelope = await ReadApiEnvelopeAsync<AdminEmailSettingsDto>(response, ct);
        return envelope is { Success: true, Data: not null }
            ? (envelope.Data, null)
            : (null, envelope?.Error?.Message ?? "Failed to save the email notification settings.");
    }

    /// <summary>
    /// Sends a test email to the calling administrator. Returns the test result, or the server
    /// error message (for example when SMTP is not configured or the rate limit applies).
    /// </summary>
    public async Task<(AdminEmailTestResultDto? Data, string? Error)> SendAdminEmailTestAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/core/admin/email-notifications/test", null, ct);
        var envelope = await ReadApiEnvelopeAsync<AdminEmailTestResultDto>(response, ct);
        return envelope is { Success: true, Data: not null }
            ? (envelope.Data, null)
            : (null, envelope?.Error?.Message ?? "The test email could not be sent.");
    }

    private static async Task<ApiEnvelope<T>?> ReadApiEnvelopeAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ApiEnvelope<T>>(JsonOptions, ct);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // -----------------------------------------------------------------------
    // Chat module admin (limits & retention)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the effective Collabora configuration: the server-configured <c>Files:Collabora:*</c>
    /// values with the administrator's edits layered on top. Returns <see langword="null"/> when the
    /// Files module is not reachable.
    /// </summary>
    public async Task<CollaboraEffectiveSettingsDto?> GetCollaboraEffectiveSettingsAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/files/admin/collabora/effective", ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var envelope = await response.Content
            .ReadFromJsonAsync<ApiEnvelope<CollaboraEffectiveSettingsDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets the effective chat limits and retention policy currently enforced by the Chat module.
    /// Returns <see langword="null"/> when the Chat module is not reachable.
    /// </summary>
    public async Task<ChatEffectiveSettingsDto?> GetChatEffectiveSettingsAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/chat/admin/settings/effective", ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var envelope = await response.Content
            .ReadFromJsonAsync<ApiEnvelope<ChatEffectiveSettingsDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Runs the chat retention/archiving sweep immediately instead of waiting for the next
    /// scheduled pass. Returns <see langword="null"/> when the Chat module is not reachable.
    /// </summary>
    public async Task<ChatRetentionSweepResultDto?> RunChatRetentionSweepAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/chat/admin/retention/sweep", null, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var envelope = await response.Content
            .ReadFromJsonAsync<ApiEnvelope<ChatRetentionSweepResultDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets the effective file versioning policy: the server-configured <c>Files:VersionRetention</c>
    /// values with the administrator's <c>/admin/files</c> edits layered on top. Returns
    /// <see langword="null"/> when the Files module is not reachable.
    /// </summary>
    public async Task<FileVersioningEffectiveSettingsDto?> GetFileVersioningEffectiveSettingsAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/files/admin/versioning/effective", ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var envelope = await response.Content
            .ReadFromJsonAsync<ApiEnvelope<FileVersioningEffectiveSettingsDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Runs the file version retention pass immediately instead of waiting for the next scheduled
    /// pass. Returns <see langword="null"/> when the Files module is not reachable.
    /// </summary>
    public async Task<FileVersionPruneResultDto?> RunFileVersionPruneAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/files/admin/versioning/prune", null, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var envelope = await response.Content
            .ReadFromJsonAsync<ApiEnvelope<FileVersionPruneResultDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets a specific setting for the current authenticated user.
    /// </summary>
    public async Task<UserSettingDto?> GetUserSettingAsync(string module, string key, CancellationToken ct = default)
    {
        var response = await _http.GetAsync(
            $"api/v1/core/user-settings/{Uri.EscapeDataString(module)}/{Uri.EscapeDataString(key)}", ct);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<UserSettingDto>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Creates or updates a setting for the current authenticated user.
    /// </summary>
    public async Task<bool> UpsertUserSettingAsync(string module, string key, UpsertUserSettingDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/core/user-settings/{Uri.EscapeDataString(module)}/{Uri.EscapeDataString(key)}",
            dto,
            ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Media Library
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the current user's media library paths.
    /// </summary>
    public async Task<MediaLibraryPathsResponse?> GetMediaLibraryPathsAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/media-library/paths", ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<MediaLibraryPathsResponse>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Updates the current user's media library paths.
    /// </summary>
    public async Task<bool> UpdateMediaLibraryPathsAsync(MediaLibraryPathsResponse paths, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync("api/v1/media-library/paths", paths, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Triggers a media library scan for the specified media type.
    /// </summary>
    public async Task<MediaScanResultResponse?> ScanMediaLibraryAsync(string mediaType, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/media-library/scan", new { mediaType }, ct);
        if (!response.IsSuccessStatusCode)
        {
            var errorText = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException(errorText);
        }
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<MediaScanResultResponse>>(ct);
        return envelope?.Data;
    }

    // -----------------------------------------------------------------------
    // Health
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the system health report.
    /// </summary>
    public async Task<HealthReportDto?> GetHealthAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<HealthReportDto>>("api/v1/core/admin/health", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets the status of all tracked background services.
    /// </summary>
    public async Task<IReadOnlyList<BackgroundServiceStatusDto>> GetBackgroundServicesAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<BackgroundServiceStatusDto>>>(
            "api/v1/core/admin/background-services", JsonOptions, ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Gets the live system status (CPU, memory, traffic, presence, background tasks)
    /// for the admin System page.
    /// </summary>
    public async Task<AdminSystemStatusDto?> GetSystemStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<AdminSystemStatusDto>>(
            "api/v1/core/admin/system", JsonOptions, ct);
        return envelope?.Data;
    }

    // -----------------------------------------------------------------------
    // Sync Device Status (Admin)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets sync status for all registered devices across all users (admin-only).
    /// </summary>
    public async Task<IReadOnlyList<DeviceSyncStatusDto>> ListDeviceSyncStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<DeviceSyncStatusDto>>>(
            "api/v1/files/sync/admin/device-status", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Activates or deactivates a sync device (admin-only).
    /// </summary>
    public async Task SetDeviceActiveAsync(Guid deviceId, bool isActive, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/files/sync/admin/device/{deviceId}/active",
            new { isActive }, ct);
        response.EnsureSuccessStatusCode();
    }

    // -----------------------------------------------------------------------
    // Notifications
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets unread notifications for the current user.
    /// </summary>
    public async Task<IReadOnlyList<NotificationDto>> GetUnreadNotificationsAsync(int maxResults = 25, CancellationToken ct = default)
    {
        var response = await _http.GetAsync($"api/v1/notifications/unread?maxResults={Math.Clamp(maxResults, 1, 200)}", ct);
        if (!response.IsSuccessStatusCode)
        {
            return [];
        }

        var json = await response.Content.ReadAsStringAsync(ct);

        using var document = JsonDocument.Parse(json);
        if (!TryGetPropertyIgnoreCase(document.RootElement, "data", out var dataElement))
        {
            return [];
        }

        if (dataElement.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(dataElement, "data", out var nestedData))
        {
            dataElement = nestedData;
        }

        return JsonSerializer.Deserialize<IReadOnlyList<NotificationDto>>(dataElement.GetRawText(), JsonOptions) ?? [];
    }

    /// <summary>
    /// Gets unread notification count for the current user.
    /// </summary>
    public async Task<int> GetUnreadNotificationCountAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/notifications/unread-count", ct);
        if (!response.IsSuccessStatusCode)
        {
            return 0;
        }

        var json = await response.Content.ReadAsStringAsync(ct);

        using var document = JsonDocument.Parse(json);
        if (!TryGetPropertyIgnoreCase(document.RootElement, "data", out var dataElement))
        {
            return 0;
        }

        if (dataElement.ValueKind == JsonValueKind.Object && TryGetPropertyIgnoreCase(dataElement, "data", out var nestedData))
        {
            dataElement = nestedData;
        }

        return dataElement.ValueKind == JsonValueKind.Number && dataElement.TryGetInt32(out var count)
            ? count
            : 0;
    }

    /// <summary>
    /// Marks a notification as read.
    /// </summary>
    public async Task MarkNotificationReadAsync(Guid notificationId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/notifications/{notificationId}/mark-read", null, ct);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Marks all notifications as read.
    /// </summary>
    public async Task MarkAllNotificationsReadAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/notifications/mark-all-read", null, ct);
        response.EnsureSuccessStatusCode();
    }

    // -----------------------------------------------------------------------
    // Admin broadcasts
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the active administrator broadcast for the current user, if any.
    /// </summary>
    public async Task<ActiveAdminBroadcastDto?> GetActiveAdminBroadcastAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/core/broadcasts/active", ct);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<ActiveAdminBroadcastDto?>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Records that the current user dismissed a broadcast so it is never shown again.
    /// </summary>
    public async Task DismissAdminBroadcastAsync(Guid broadcastId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/core/broadcasts/{broadcastId}/dismiss", null, ct);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Lists broadcasts for the admin history view, newest first.
    /// </summary>
    public async Task<IReadOnlyList<AdminBroadcastDto>> ListAdminBroadcastsAsync(int take = 100, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<AdminBroadcastDto>>>(
            $"api/v1/core/admin/broadcasts?take={Math.Clamp(take, 1, 500)}", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Creates a broadcast and delivers it immediately, or schedules it for later.
    /// </summary>
    public async Task<AdminBroadcastDto?> CreateAdminBroadcastAsync(CreateAdminBroadcastRequest request, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/core/admin/broadcasts", request, ct);
        response.EnsureSuccessStatusCode();
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<AdminBroadcastDto>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Delivers a scheduled broadcast immediately.
    /// </summary>
    public async Task<bool> SendAdminBroadcastNowAsync(Guid broadcastId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/core/admin/broadcasts/{broadcastId}/send-now", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Permanently deletes a broadcast and its dismissal records.
    /// </summary>
    public async Task<bool> DeleteAdminBroadcastAsync(Guid broadcastId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/admin/broadcasts/{broadcastId}", ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Quotas (Admin)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets a specific user's storage quota (admin).
    /// </summary>
    public async Task<QuotaResponse?> GetUserQuotaAsync(Guid targetUserId, CancellationToken ct = default)
    {
        var response = await _http.GetAsync($"api/v1/files/quota/{targetUserId}", ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<QuotaResponse>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets all user quotas (admin). Returns a dictionary keyed by UserId.
    /// </summary>
    public async Task<Dictionary<Guid, QuotaResponse>> GetAllQuotasAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/files/quota/all", ct);
        if (!response.IsSuccessStatusCode)
            return [];
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<List<QuotaResponse>>>(JsonOptions, ct);
        return envelope?.Data?.ToDictionary(q => q.UserId) ?? [];
    }

    /// <summary>
    /// Sets a user's storage quota in bytes (admin). 0 = unlimited.
    /// </summary>
    public async Task<bool> SetUserQuotaAsync(Guid targetUserId, long maxBytes, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/files/quota/{targetUserId}",
            new { maxBytes }, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Lists Files admin shared folders.
    /// </summary>
    public async Task<IReadOnlyList<AdminSharedFolderResponse>> ListAdminSharedFoldersAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<AdminSharedFolderResponse>>>(
            "api/v1/files/admin/shared-folders", JsonOptions, ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Browses directories beneath the local filesystem root.
    /// </summary>
    public async Task<AdminSharedFolderBrowseResponse> BrowseAdminSharedFolderDirectoriesAsync(string? path = null, CancellationToken ct = default)
    {
        var requestUri = string.IsNullOrWhiteSpace(path)
            ? "api/v1/files/admin/shared-folders/browse"
            : $"api/v1/files/admin/shared-folders/browse?path={Uri.EscapeDataString(path)}";

        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<AdminSharedFolderBrowseResponse>>(requestUri, JsonOptions, ct);
        return envelope?.Data ?? new AdminSharedFolderBrowseResponse();
    }

    /// <summary>
    /// Creates a Files admin shared folder.
    /// </summary>
    public async Task<AdminSharedFolderResponse?> CreateAdminSharedFolderAsync(SaveAdminSharedFolderRequest request, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/files/admin/shared-folders", request, JsonOptions, ct);
        await EnsureSuccessStatusAsync(response, ct);
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<AdminSharedFolderResponse>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Updates a Files admin shared folder.
    /// </summary>
    public async Task<AdminSharedFolderResponse?> UpdateAdminSharedFolderAsync(Guid sharedFolderId, SaveAdminSharedFolderRequest request, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync($"api/v1/files/admin/shared-folders/{sharedFolderId}", request, JsonOptions, ct);
        await EnsureSuccessStatusAsync(response, ct);
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<AdminSharedFolderResponse>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Deletes a Files admin shared folder and returns cleanup job info.
    /// </summary>
    public async Task<DeleteAdminSharedFolderResult?> DeleteAdminSharedFolderAsync(Guid sharedFolderId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/files/admin/shared-folders/{sharedFolderId}", ct);
        await EnsureSuccessStatusAsync(response, ct);
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<DeleteAdminSharedFolderResult>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets the cleanup status for a deleted admin shared folder.
    /// </summary>
    public async Task<AdminSharedFolderCleanupStatusResponse?> GetAdminSharedFolderCleanupStatusAsync(Guid cleanupJobId, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<AdminSharedFolderCleanupStatusResponse>>(
            $"api/v1/files/admin/shared-folders/cleanup-status/{cleanupJobId}", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Requests a full reindex of a Files admin shared folder.
    /// </summary>
    public async Task<AdminSharedFolderResponse?> RequestAdminSharedFolderReindexAsync(Guid sharedFolderId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/files/admin/shared-folders/{sharedFolderId}/reindex", null, ct);
        await EnsureSuccessStatusAsync(response, ct);
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<AdminSharedFolderResponse>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Schedules or expedites a rescan of a Files admin shared folder.
    /// </summary>
    public async Task<AdminSharedFolderResponse?> ScheduleAdminSharedFolderRescanAsync(Guid sharedFolderId, DateTime? nextScheduledScanAt, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/files/admin/shared-folders/{sharedFolderId}/rescan",
            new ScheduleAdminSharedFolderScanRequest
            {
                NextScheduledScanAt = nextScheduledScanAt,
            },
            JsonOptions,
            ct);
        await EnsureSuccessStatusAsync(response, ct);
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<AdminSharedFolderResponse>>(JsonOptions, ct);
        return envelope?.Data;
    }

    // -----------------------------------------------------------------------
    // Organizations
    // -----------------------------------------------------------------------

    /// <summary>
    /// Lists all organizations.
    /// </summary>
    public async Task<IReadOnlyList<OrganizationDto>> ListOrganizationsAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<OrganizationDto>>>(
            "api/v1/core/admin/organizations", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Creates a new organization.
    /// </summary>
    public async Task<OrganizationDto?> CreateOrganizationAsync(CreateOrganizationDto dto, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/core/admin/organizations", dto, ct);
        response.EnsureSuccessStatusCode();
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<OrganizationDto>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Updates an organization.
    /// </summary>
    public async Task<bool> UpdateOrganizationAsync(Guid id, UpdateOrganizationDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync($"api/v1/core/admin/organizations/{id}", dto, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Deletes an organization.
    /// </summary>
    public async Task<bool> DeleteOrganizationAsync(Guid id, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/admin/organizations/{id}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Lists members of an organization.
    /// </summary>
    public async Task<IReadOnlyList<OrganizationMemberDto>> ListOrganizationMembersAsync(Guid orgId, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<OrganizationMemberDto>>>(
            $"api/v1/core/admin/organizations/{orgId}/members", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Lists users that are not members of the specified organization.
    /// </summary>
    public async Task<IReadOnlyList<OrganizationMemberDto>> ListNonMembersAsync(Guid orgId, string? search = null, CancellationToken ct = default)
    {
        var url = $"api/v1/core/admin/organizations/{orgId}/non-members";
        if (!string.IsNullOrWhiteSpace(search))
            url += $"?search={Uri.EscapeDataString(search)}";
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<OrganizationMemberDto>>>(url, ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Adds a user to an organization with optional role assignments.
    /// </summary>
    public async Task<bool> AddOrganizationMemberAsync(Guid orgId, Guid userId, List<Guid>? roleIds = null, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/admin/organizations/{orgId}/members",
            new AddOrganizationMemberDto { UserId = userId, RoleIds = roleIds }, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Removes a user from an organization.
    /// </summary>
    public async Task<bool> RemoveOrganizationMemberAsync(Guid orgId, Guid userId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/admin/organizations/{orgId}/members/{userId}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Sets the org roles for a member (replaces all existing roles).
    /// </summary>
    public async Task<OrganizationMemberDto?> SetOrgMemberRolesAsync(Guid orgId, Guid userId, List<Guid> roleIds, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync(
            $"api/v1/core/admin/organizations/{orgId}/members/{userId}/roles",
            new { roleIds }, ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<OrganizationMemberDto>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Removes a single org role from a member.
    /// </summary>
    public async Task<bool> RemoveOrgMemberRoleAsync(Guid orgId, Guid userId, Guid roleId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/admin/organizations/{orgId}/members/{userId}/roles/{roleId}", ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Groups
    // -----------------------------------------------------------------------

    /// <summary>
    /// Lists groups for the specified organization.
    /// </summary>
    public async Task<IReadOnlyList<GroupDto>> ListGroupsAsync(Guid organizationId, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<GroupDto>>>(
            $"api/v1/core/admin/groups?organizationId={organizationId}", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Creates a new group.
    /// </summary>
    public async Task<GroupDto?> CreateGroupAsync(CreateGroupDto dto, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/core/admin/groups", dto, ct);
        response.EnsureSuccessStatusCode();
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<GroupDto>>(ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Updates a group.
    /// </summary>
    public async Task<bool> UpdateGroupAsync(Guid id, UpdateGroupDto dto, CancellationToken ct = default)
    {
        var response = await _http.PutAsJsonAsync($"api/v1/core/admin/groups/{id}", dto, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Deletes a group.
    /// </summary>
    public async Task<bool> DeleteGroupAsync(Guid id, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/admin/groups/{id}", ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Lists members of a group.
    /// </summary>
    public async Task<IReadOnlyList<GroupMemberDto>> ListGroupMembersAsync(Guid groupId, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<GroupMemberDto>>>(
            $"api/v1/core/admin/groups/{groupId}/members", ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Adds a user to a group.
    /// </summary>
    public async Task<bool> AddGroupMemberAsync(Guid groupId, Guid userId, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/admin/groups/{groupId}/members",
            new AddGroupMemberDto { UserId = userId }, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Removes a user from a group.
    /// </summary>
    public async Task<bool> RemoveGroupMemberAsync(Guid groupId, Guid userId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/admin/groups/{groupId}/members/{userId}", ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Current User Profile
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the current authenticated user's profile.
    /// </summary>
    public async Task<UserProfileResponse?> GetCurrentUserProfileAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/core/auth/user", ct);
        if (!response.IsSuccessStatusCode)
            return null;
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<UserProfileResponse>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Changes the current user's password.
    /// </summary>
    public async Task<(bool Success, string? ErrorMessage)> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync("api/v1/core/auth/password/change", request, ct);
        if (response.IsSuccessStatusCode)
        {
            return (true, null);
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        return (false, body);
    }

    /// <summary>
    /// Uploads an avatar image for the specified user.
    /// </summary>
    public async Task<string?> UploadAvatarAsync(Guid userId, StreamContent fileContent, string fileName, CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent();
        form.Add(fileContent, "file", fileName);

        var response = await _http.PostAsync($"api/v1/core/users/{userId}/avatar", form, ct);
        if (!response.IsSuccessStatusCode)
            return null;

        var json = await response.Content.ReadAsStringAsync(ct);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("data", out var data) &&
            data.TryGetProperty("avatarUrl", out var url))
        {
            return url.GetString();
        }

        return null;
    }

    /// <summary>
    /// Deletes the avatar for the specified user.
    /// </summary>
    public async Task<bool> DeleteAvatarAsync(Guid userId, CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync($"api/v1/core/users/{userId}/avatar", ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Search
    // -----------------------------------------------------------------------

    /// <summary>
    /// Executes a full-text search query.
    /// </summary>
    public async Task<SearchResultDto?> SearchAsync(
        string query,
        string? module = null,
        string? type = null,
        int page = 1,
        int pageSize = 20,
        string sort = "relevance",
        CancellationToken ct = default)
    {
        var url = $"api/v1/search?q={Uri.EscapeDataString(query)}&page={page}&pageSize={pageSize}&sort={Uri.EscapeDataString(sort)}";
        if (!string.IsNullOrWhiteSpace(module))
            url += $"&module={Uri.EscapeDataString(module)}";
        if (!string.IsNullOrWhiteSpace(type))
            url += $"&type={Uri.EscapeDataString(type)}";

        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<SearchResultDto>>(url, JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Returns autocomplete suggestions for a search prefix.
    /// </summary>
    public async Task<IReadOnlyList<SearchResultItem>?> SearchSuggestAsync(
        string query,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
            return [];

        var url = $"api/v1/search/suggest?q={Uri.EscapeDataString(query)}";
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<SearchResultItem>>>(url, JsonOptions, ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Returns comprehensive search admin status (index stats, queue depth, reindex progress).
    /// </summary>
    public async Task<SearchAdminStatusDto?> GetSearchAdminStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<SearchAdminStatusDto>>(
            "api/v1/search/admin/status", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Triggers a full search reindex of all modules.
    /// </summary>
    public async Task<bool> TriggerSearchReindexAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/search/admin/reindex", null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Triggers a search reindex for a specific module.
    /// </summary>
    public async Task<bool> TriggerSearchModuleReindexAsync(string moduleId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync($"api/v1/search/admin/reindex/{Uri.EscapeDataString(moduleId)}", null, ct);
        return response.IsSuccessStatusCode;
    }

    // -----------------------------------------------------------------------
    // Updates
    // -----------------------------------------------------------------------

    /// <summary>
    /// Checks whether a newer version of DotNetCloud is available.
    /// </summary>
    public async Task<UpdateCheckResult?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<UpdateCheckResult>>(
            "api/v1/core/updates/check", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Returns a list of recent releases.
    /// </summary>
    public async Task<IReadOnlyList<ReleaseInfo>> GetRecentReleasesAsync(int count = 5, CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<IReadOnlyList<ReleaseInfo>>>(
            $"api/v1/core/updates/releases?count={count}", JsonOptions, ct);
        return envelope?.Data ?? [];
    }

    /// <summary>
    /// Returns the latest release.
    /// </summary>
    public async Task<ReleaseInfo?> GetLatestReleaseAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<ReleaseInfo>>(
            "api/v1/core/updates/releases/latest", JsonOptions, ct);
        return envelope?.Data;
    }

    // -----------------------------------------------------------------------
    // Multi-factor authentication (self-service)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Gets the current user's MFA state: whether TOTP is enabled, whether a previous
    /// authenticator key can be reused, and whether an administrator requires MFA for everyone.
    /// </summary>
    public async Task<MfaStatusResponse?> GetMfaStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<MfaStatusResponse>>(
            "api/v1/core/auth/mfa/status", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Disables TOTP for the current user. The authenticator key is retained so MFA can be
    /// re-enabled later with the same authenticator entry. A current authenticator code or
    /// recovery code is required: a live session alone must not switch the second factor off.
    /// </summary>
    public async Task<(bool Success, string? ErrorCode, string? ErrorMessage)> DisableMfaAsync(
        string code,
        CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            "api/v1/core/auth/mfa/totp/disable",
            new { code },
            JsonOptions,
            ct);
        if (response.IsSuccessStatusCode)
        {
            return (true, null, null);
        }

        try
        {
            var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<object>>(JsonOptions, ct);
            return (false, envelope?.Error?.Code, envelope?.Error?.Message);
        }
        catch
        {
            return (false, null, null);
        }
    }

    // -----------------------------------------------------------------------
    // -------------------------------------------------------------------------
    // Admin CLI (dncc)
    // -------------------------------------------------------------------------

    /// <summary>Gets the Admin CLI catalog and feature availability.</summary>
    public async Task<AdminCliApiResult<AdminCliCatalogDto>> GetAdminCliCatalogAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/core/admin/cli/catalog", ct);
        return await ReadAdminCliResponseAsync<AdminCliCatalogDto>(response, ct);
    }

    /// <summary>Gets Admin CLI feature availability.</summary>
    public async Task<AdminCliApiResult<AdminCliAvailabilityDto>> GetAdminCliAvailabilityAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/core/admin/cli/availability", ct);
        return await ReadAdminCliResponseAsync<AdminCliAvailabilityDto>(response, ct);
    }

    /// <summary>Requests a one-time confirmation token for a destructive command.</summary>
    public async Task<AdminCliApiResult<AdminCliConfirmResponseDto>> RequestAdminCliConfirmAsync(string command, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            "api/v1/core/admin/cli/confirm", new { command }, JsonOptions, ct);
        return await ReadAdminCliResponseAsync<AdminCliConfirmResponseDto>(response, ct);
    }

    /// <summary>Gets the current admin's recent command history.</summary>
    public async Task<AdminCliApiResult<List<AdminCliHistoryEntryDto>>> GetAdminCliHistoryAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/core/admin/cli/history", ct);
        return await ReadAdminCliResponseAsync<List<AdminCliHistoryEntryDto>>(response, ct);
    }

    /// <summary>Clears the current admin's command history.</summary>
    public async Task<AdminCliApiResult<object>> ClearAdminCliHistoryAsync(CancellationToken ct = default)
    {
        var response = await _http.DeleteAsync("api/v1/core/admin/cli/history", ct);
        return await ReadAdminCliResponseAsync<object>(response, ct);
    }

    /// <summary>Starts an Admin CLI command.</summary>
    public async Task<AdminCliApiResult<AdminCliSessionSummaryDto>> StartAdminCliSessionAsync(
        string command, string? confirmToken, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            "api/v1/core/admin/cli/sessions", new { command, confirmToken }, JsonOptions, ct);
        return await ReadAdminCliResponseAsync<AdminCliSessionSummaryDto>(response, ct);
    }

    /// <summary>Gets the current admin's running or finished-awaiting-dismissal session.</summary>
    public async Task<AdminCliApiResult<AdminCliSessionSummaryDto?>> GetCurrentAdminCliSessionAsync(CancellationToken ct = default)
    {
        var response = await _http.GetAsync("api/v1/core/admin/cli/sessions/current", ct);
        return await ReadAdminCliResponseAsync<AdminCliSessionSummaryDto?>(response, ct);
    }

    /// <summary>Sends a line of input to a running Admin CLI session.</summary>
    public async Task<AdminCliApiResult<object>> SendAdminCliInputAsync(Guid sessionId, string text, CancellationToken ct = default)
    {
        var response = await _http.PostAsJsonAsync(
            $"api/v1/core/admin/cli/sessions/{sessionId}/input", new { text }, JsonOptions, ct);
        return await ReadAdminCliResponseAsync<object>(response, ct);
    }

    /// <summary>Requests cancellation of an Admin CLI session.</summary>
    public async Task<AdminCliApiResult<object>> CancelAdminCliSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/cli/sessions/{sessionId}/cancel", null, ct);
        return await ReadAdminCliResponseAsync<object>(response, ct);
    }

    /// <summary>Dismisses a finished Admin CLI session (or cancels and dismisses a running one).</summary>
    public async Task<AdminCliApiResult<object>> CloseAdminCliSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var response = await _http.PostAsync(
            $"api/v1/core/admin/cli/sessions/{sessionId}/close", null, ct);
        return await ReadAdminCliResponseAsync<object>(response, ct);
    }

    private static async Task<AdminCliApiResult<T>> ReadAdminCliResponseAsync<T>(
        HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<T>>(JsonOptions, ct);
            if (response.IsSuccessStatusCode && envelope is not null && envelope.Success)
            {
                return AdminCliApiResult<T>.Ok(envelope.Data);
            }

            return AdminCliApiResult<T>.Fail(
                envelope?.Error?.Code,
                envelope?.Error?.Message ?? $"Request failed ({(int)response.StatusCode}).");
        }
        catch
        {
            return AdminCliApiResult<T>.Fail(
                null,
                response.IsSuccessStatusCode ? null : $"Request failed ({(int)response.StatusCode}).");
        }
    }

    // Response envelope
    // -----------------------------------------------------------------------

    /// <summary>
    /// Standard API response envelope for deserialization.
    /// </summary>
    internal sealed class ApiEnvelope<T>
    {
        public bool Success { get; set; }
        public T? Data { get; set; }
        public ApiEnvelopeError? Error { get; set; }
    }

    internal sealed class ApiEnvelopeError
    {
        public string? Code { get; set; }
        public string? Message { get; set; }
    }

    // -----------------------------------------------------------------------
    // Default user content (Admin)
    // -----------------------------------------------------------------------

    /// <summary>Gets the effective default-content state and validation summary.</summary>
    public async Task<DefaultUserContentStatusDto?> GetDefaultContentStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<DefaultUserContentStatusDto>>(
            "api/v1/files/admin/default-content/effective", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Browses the template directory (read-only).</summary>
    public async Task<DefaultContentBrowseResultDto?> BrowseDefaultContentAsync(string? path = null, CancellationToken ct = default)
    {
        var requestUri = string.IsNullOrWhiteSpace(path)
            ? "api/v1/files/admin/default-content/browse"
            : $"api/v1/files/admin/default-content/browse?path={Uri.EscapeDataString(path)}";

        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<DefaultContentBrowseResultDto>>(requestUri, JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Adds the stock default folders (additive only).</summary>
    public async Task<int> SeedDefaultContentAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/files/admin/default-content/seed-defaults", null, ct);
        await EnsureSuccessStatusAsync(response, ct);
        return 0;
    }

    /// <summary>
    /// Previews or runs convergence. A 409 response carries the preview with
    /// <see cref="DefaultContentReconcileResultDto.RequiresConfirmation"/> set.
    /// </summary>
    public async Task<DefaultContentReconcileResultDto?> ReconcileDefaultContentAsync(
        bool dryRun,
        bool publishUpdates,
        bool overwriteModified,
        bool confirmDeletions,
        bool confirmOverwrites,
        CancellationToken ct = default)
    {
        var uri = "api/v1/files/admin/default-content/reconcile"
            + $"?dryRun={dryRun.ToString().ToLowerInvariant()}"
            + $"&publishUpdates={publishUpdates.ToString().ToLowerInvariant()}"
            + $"&overwriteModified={overwriteModified.ToString().ToLowerInvariant()}"
            + $"&confirmDeletions={confirmDeletions.ToString().ToLowerInvariant()}"
            + $"&confirmOverwrites={confirmOverwrites.ToString().ToLowerInvariant()}";

        var response = await _http.PostAsync(uri, null, ct);

        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            var conflict = await response.Content.ReadFromJsonAsync<ApiEnvelope<DefaultContentReconcileResultDto>>(JsonOptions, ct);
            return conflict?.Data;
        }

        await EnsureSuccessStatusAsync(response, ct);
        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<DefaultContentReconcileResultDto>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Gets convergence queue counts by status.</summary>
    public async Task<DefaultContentQueueStatusDto?> GetDefaultContentQueueStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<DefaultContentQueueStatusDto>>(
            "api/v1/files/admin/default-content/reconcile-status", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Dry run for one user (or all users when null).</summary>
    public async Task<DefaultContentReconcileResultDto?> PreviewDefaultContentAsync(Guid? userId = null, CancellationToken ct = default)
    {
        var uri = userId.HasValue
            ? $"api/v1/files/admin/default-content/preview?userId={userId.Value}"
            : "api/v1/files/admin/default-content/preview";

        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<DefaultContentReconcileResultDto>>(uri, JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>Absolute-path URL of the template ZIP export (leading slash so it resolves from any page).</summary>
    public string DefaultContentExportUrl => "/api/v1/files/admin/default-content/export";

    private static async Task EnsureSuccessStatusAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var message = await ReadApiErrorMessageAsync(response, ct);
        throw new HttpRequestException(message, inner: null, response.StatusCode);
    }

    private static async Task<string> ReadApiErrorMessageAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(body))
        {
            return $"Request failed with status code {(int)response.StatusCode}.";
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (TryGetPropertyIgnoreCase(document.RootElement, "error", out var errorElement)
                && errorElement.ValueKind == JsonValueKind.Object
                && TryGetPropertyIgnoreCase(errorElement, "message", out var messageElement)
                && messageElement.ValueKind == JsonValueKind.String)
            {
                return messageElement.GetString() ?? body;
            }

            if (TryGetPropertyIgnoreCase(document.RootElement, "message", out var rootMessage)
                && rootMessage.ValueKind == JsonValueKind.String)
            {
                return rootMessage.GetString() ?? body;
            }
        }
        catch (JsonException)
        {
        }

        return body;
    }

    // -----------------------------------------------------------------------
    // Backup (Admin)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Triggers an immediate backup on the server.
    /// </summary>
    /// <param name="outputPath">Optional explicit output path for the backup archive.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The backup result.</returns>
    public async Task<BackupResult?> RunBackupAsync(string? outputPath = null, CancellationToken ct = default)
    {
        var url = "api/v1/core/admin/backup/run";
        if (!string.IsNullOrWhiteSpace(outputPath))
            url += $"?outputPath={Uri.EscapeDataString(outputPath)}";

        var response = await _http.PostAsync(url, null, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadApiErrorMessageAsync(response, ct);
            throw new HttpRequestException(error, null, response.StatusCode);
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<BackupResult>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Starts a backup in the background (returns as soon as the job is queued). Poll
    /// <see cref="GetBackupStatusAsync"/> for progress and completion. Use this instead of
    /// <see cref="RunBackupAsync"/> for large datasets, since a synchronous HTTP request is bounded
    /// by the client timeout.
    /// </summary>
    /// <param name="outputPath">Optional explicit output path for the backup archive.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> when the job started; <see langword="false"/> when one is already running.</returns>
    public async Task<bool> StartBackupAsync(string? outputPath = null, CancellationToken ct = default)
    {
        var url = "api/v1/core/admin/backup/start";
        if (!string.IsNullOrWhiteSpace(outputPath))
            url += $"?outputPath={Uri.EscapeDataString(outputPath)}";

        var response = await _http.PostAsync(url, null, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            return false;

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadApiErrorMessageAsync(response, ct);
            throw new HttpRequestException(error, null, response.StatusCode);
        }

        return true;
    }

    /// <summary>
    /// Requests cancellation of the running background backup.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><see langword="true"/> when cancellation was requested.</returns>
    public async Task<bool> CancelBackupAsync(CancellationToken ct = default)
    {
        var response = await _http.PostAsync("api/v1/core/admin/backup/cancel", null, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            return false;

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadApiErrorMessageAsync(response, ct);
            throw new HttpRequestException(error, null, response.StatusCode);
        }

        return true;
    }

    /// <summary>
    /// Rotates the OpenIddict signing and encryption keys immediately (admin).
    /// Backs up the existing keys, generates fresh keys, and returns the new key IDs.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The rotation result (new key IDs + backup path), or null on failure.</returns>
    public async Task<OidcKeyRotationResult?> RotateOidcKeysAsync(CancellationToken ct = default)
    {
        var url = "api/v1/core/admin/security/rotate-oidc-keys";
        var response = await _http.PostAsync(url, null, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadApiErrorMessageAsync(response, ct);
            throw new HttpRequestException(error, null, response.StatusCode);
        }

        var envelope = await response.Content.ReadFromJsonAsync<ApiEnvelope<OidcKeyRotationResult>>(JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gets the OpenIddict key-rotation status (whether a restart is pending to activate
    /// newly rotated keys).
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The rotation status, or null on failure.</returns>
    public async Task<OidcKeyRotationStatus?> GetOidcKeyRotationStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<OidcKeyRotationStatus>>(
            "api/v1/core/admin/security/oidc-key-rotation-status", JsonOptions, ct);
        return envelope?.Data;
    }

    /// <summary>
    /// Gracefully restarts the DotNetCloud server (admin). Returns 202 immediately; the
    /// server stops after a short delay and systemd (Restart=always) brings it back up.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns><c>true</c> if the restart was accepted.</returns>
    public async Task<bool> RestartServerAsync(CancellationToken ct = default)
    {
        var url = "api/v1/core/admin/restart";
        var response = await _http.PostAsync(url, null, ct);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Gets the current backup status (whether a backup is running and last backup info).
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The backup status.</returns>
    public async Task<BackupStatusInfo?> GetBackupStatusAsync(CancellationToken ct = default)
    {
        var envelope = await _http.GetFromJsonAsync<ApiEnvelope<BackupStatusInfo>>(
            "api/v1/core/admin/backup/status", JsonOptions, ct);
        return envelope?.Data;
    }
}

/// <summary>
/// DTO for deserializing the health report from the admin API.
/// </summary>
public sealed class HealthReportDto
{
    public string Status { get; set; } = string.Empty;
    public Dictionary<string, HealthEntryDto> Entries { get; set; } = [];
}

/// <summary>
/// Individual health check entry.
/// </summary>
public sealed class HealthEntryDto
{
    public string Status { get; set; } = string.Empty;
    public string? Description { get; set; }
    public double Duration { get; set; }
    public Dictionary<string, object>? Data { get; set; }
}

/// <summary>
/// Status snapshot for a tracked background service.
/// </summary>
public sealed class BackgroundServiceStatusDto
{
    public string ServiceName { get; set; } = string.Empty;
    public DateTimeOffset LastRunAt { get; set; }
    public double LastRunDurationMs { get; set; }
    public bool LastRunSuccess { get; set; }
    public string? LastRunMessage { get; set; }
    public int TotalRuns { get; set; }
    public int TotalFailures { get; set; }
}

/// <summary>
/// Admin view of a device's sync status including lag.
/// </summary>
public sealed class DeviceSyncStatusDto
{
    public Guid DeviceId { get; set; }
    public Guid UserId { get; set; }
    public string? UserDisplayName { get; set; }
    public string DeviceName { get; set; } = string.Empty;
    public string? Platform { get; set; }
    public string? ClientVersion { get; set; }
    public bool IsActive { get; set; }
    public long CurrentSequence { get; set; }
    public long? LastAcknowledgedSequence { get; set; }
    public long Lag { get; set; }
    public DateTime LastSeenAt { get; set; }
    public DateTime? CursorUpdatedAt { get; set; }
}

/// <summary>
/// Response DTO for user storage quota.
/// </summary>
public sealed class QuotaResponse
{
    public Guid UserId { get; set; }
    public long MaxBytes { get; set; }
    public long UsedBytes { get; set; }
    public long RemainingBytes { get; set; }
    public double UsagePercent { get; set; }
}

/// <summary>
/// Media library paths for the current user.
/// </summary>
public sealed class MediaLibraryPathsResponse
{
    /// <summary>Path to photos directory.</summary>
    public string PhotosPath { get; set; } = string.Empty;

    /// <summary>Path to music directory.</summary>
    public string MusicPath { get; set; } = string.Empty;

    /// <summary>Path to video directory.</summary>
    public string VideoPath { get; set; } = string.Empty;

    /// <summary>Configured photo-library sources.</summary>
    public IReadOnlyList<MediaLibrarySource> PhotosSources { get; set; } = [];

    /// <summary>Configured music-library sources.</summary>
    public IReadOnlyList<MediaLibrarySource> MusicSources { get; set; } = [];

    /// <summary>Configured video-library sources.</summary>
    public IReadOnlyList<MediaLibrarySource> VideoSources { get; set; } = [];
}

/// <summary>
/// Result of a media library scan operation.
/// </summary>
public sealed class MediaScanResultResponse
{
    /// <summary>Total media files found in the directory.</summary>
    public int TotalFound { get; set; }

    /// <summary>Files successfully imported.</summary>
    public int Imported { get; set; }

    /// <summary>Files skipped (already imported).</summary>
    public int Skipped { get; set; }

    /// <summary>Files that failed to import.</summary>
    public int Failed { get; set; }

    /// <summary>Indexed items removed because their source files disappeared.</summary>
    public int Removed { get; set; }

    /// <summary>Error messages for failed imports.</summary>
    public List<string> Errors { get; set; } = [];
}

/// <summary>
/// Admin status DTO for the search engine management page.
/// </summary>
public sealed class SearchAdminStatusDto
{
    /// <summary>Total documents currently in the search index.</summary>
    public int TotalDocuments { get; set; }

    /// <summary>Document counts per module.</summary>
    public Dictionary<string, int> DocumentsPerModule { get; set; } = [];

    /// <summary>When the last full reindex completed.</summary>
    public DateTimeOffset? LastFullReindexAt { get; set; }

    /// <summary>When the last incremental index completed.</summary>
    public DateTimeOffset? LastIncrementalIndexAt { get; set; }

    /// <summary>Number of items waiting in the real-time indexing queue.</summary>
    public int PendingQueueCount { get; set; }

    /// <summary>Total documents processed by the real-time indexer since startup.</summary>
    public long RealtimeProcessed { get; set; }

    /// <summary>Total failed real-time indexing operations since startup.</summary>
    public long RealtimeFailed { get; set; }

    /// <summary>Whether a full reindex is currently in progress.</summary>
    public bool IsReindexing { get; set; }

    /// <summary>Live progress data for an active reindex, or null.</summary>
    public ReindexProgressDto? ReindexProgress { get; set; }

    /// <summary>Most recent indexing job (any type).</summary>
    public IndexingJobDto? LastJob { get; set; }

    /// <summary>Most recent completed full reindex job.</summary>
    public LastFullReindexJobDto? LastFullReindexJob { get; set; }
}

/// <summary>
/// Live progress of an active full reindex operation.
/// </summary>
public sealed class ReindexProgressDto
{
    /// <summary>Module currently being indexed.</summary>
    public string? CurrentModule { get; set; }

    /// <summary>Documents processed so far.</summary>
    public int DocumentsProcessed { get; set; }

    /// <summary>Total documents to process.</summary>
    public int DocumentsTotal { get; set; }

    /// <summary>When the reindex started.</summary>
    public DateTimeOffset? StartedAt { get; set; }
}

/// <summary>
/// Summary of a recent indexing job.
/// </summary>
public sealed class IndexingJobDto
{
    /// <summary>Job identifier.</summary>
    public Guid Id { get; set; }

    /// <summary>Module targeted, or null for global.</summary>
    public string? ModuleId { get; set; }

    /// <summary>Job type (Full, Incremental).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Job status (Pending, Running, Completed, Failed).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>When the job started.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>When the job completed.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Documents processed.</summary>
    public int DocumentsProcessed { get; set; }

    /// <summary>Total documents in the job.</summary>
    public int DocumentsTotal { get; set; }

    /// <summary>Error message if failed.</summary>
    public string? ErrorMessage { get; set; }
}

/// <summary>
/// Summary of the last completed full reindex.
/// </summary>
public sealed class LastFullReindexJobDto
{
    /// <summary>When the reindex completed.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Documents processed.</summary>
    public int DocumentsProcessed { get; set; }

    /// <summary>Total documents found.</summary>
    public int DocumentsTotal { get; set; }

    /// <summary>Duration in seconds.</summary>
    public double? DurationSeconds { get; set; }
}

/// <summary>
/// Response DTO for the module availability check endpoint.
/// </summary>
public sealed class ModuleAvailabilityDto
{
    /// <summary>Whether the module is installed.</summary>
    public bool Installed { get; set; }
}

/// <summary>
/// Response DTO for user role queries.
/// </summary>
internal sealed class UserRolesResponse
{
    /// <summary>The list of role names assigned to the user.</summary>
    public List<string> Roles { get; set; } = new();
}
