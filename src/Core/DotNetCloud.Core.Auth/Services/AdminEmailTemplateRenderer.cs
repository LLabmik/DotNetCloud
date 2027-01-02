using System.Net;
using System.Text;
using DotNetCloud.Core.DTOs;
using Microsoft.Extensions.Configuration;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>Input for <see cref="AdminEmailTemplateRenderer"/>.</summary>
public sealed class AdminEmailTemplateModel
{
    /// <summary>Short email title (also used in the subject).</summary>
    public required string Title { get; init; }

    /// <summary>Summary paragraph.</summary>
    public required string Summary { get; init; }

    /// <summary>Optional detail rows.</summary>
    public IReadOnlyList<AdminEmailDetailRow>? DetailRows { get; init; }

    /// <summary>Optional relative or absolute action URL.</summary>
    public string? ActionUrl { get; init; }

    /// <summary>Effective public base URL used to build the action link.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Organisation name shown in the header and subject.</summary>
    public string OrganizationName { get; init; } = "DotNetCloud";

    /// <summary>When the event happened (UTC).</summary>
    public DateTime OccurredAtUtc { get; init; }
}

/// <summary>
/// Renders the plain HTML layout shared by all administrator notification emails.
/// Every dynamic value is HTML-encoded; no logo or images are included.
/// </summary>
public sealed class AdminEmailTemplateRenderer
{
    /// <summary>Resolves the organisation name from configuration (<c>organizationName</c>), defaulting to DotNetCloud.</summary>
    /// <param name="configuration">The server configuration, or <see langword="null"/>.</param>
    public static string ResolveOrganizationName(IConfiguration? configuration)
    {
        var configured = configuration?["organizationName"];
        return string.IsNullOrWhiteSpace(configured) ? "DotNetCloud" : configured.Trim();
    }

    /// <summary>Builds the subject line.</summary>
    /// <param name="model">The template model.</param>
    public string RenderSubject(AdminEmailTemplateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return $"[{model.OrganizationName}] {model.Title}";
    }

    /// <summary>Builds the HTML body.</summary>
    /// <param name="model">The template model.</param>
    public string RenderHtml(AdminEmailTemplateModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><body style=\"font-family: Arial, Helvetica, sans-serif; color: #1f2937;\">");
        sb.Append("<div style=\"max-width: 600px; margin: 0 auto; padding: 16px;\">");
        sb.Append("<h1 style=\"font-size: 18px; margin: 0 0 16px 0;\">")
            .Append(WebUtility.HtmlEncode(model.OrganizationName))
            .Append("</h1>");
        sb.Append("<h2 style=\"font-size: 20px; margin: 0 0 8px 0;\">")
            .Append(WebUtility.HtmlEncode(model.Title))
            .Append("</h2>");
        sb.Append("<p style=\"margin: 0 0 16px 0;\">")
            .Append(WebUtility.HtmlEncode(model.Summary))
            .Append("</p>");

        var rows = new List<AdminEmailDetailRow>();
        if (model.DetailRows is not null)
        {
            rows.AddRange(model.DetailRows);
        }

        if (model.OccurredAtUtc != default)
        {
            rows.Add(new AdminEmailDetailRow(
                "Time (UTC)",
                model.OccurredAtUtc.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)));
        }

        if (rows.Count > 0)
        {
            sb.Append("<table style=\"border-collapse: collapse; width: 100%; margin: 0 0 16px 0;\">");
            foreach (var row in rows)
            {
                sb.Append("<tr>");
                sb.Append("<td style=\"padding: 4px 8px 4px 0; vertical-align: top; font-weight: bold;\">")
                    .Append(WebUtility.HtmlEncode(row.Label))
                    .Append("</td>");
                sb.Append("<td style=\"padding: 4px 0; vertical-align: top;\">")
                    .Append(WebUtility.HtmlEncode(row.Value))
                    .Append("</td>");
                sb.Append("</tr>");
            }

            sb.Append("</table>");
        }

        var actionHref = BuildActionUrl(model.BaseUrl, model.ActionUrl);
        if (!string.IsNullOrEmpty(actionHref))
        {
            sb.Append("<p style=\"margin: 0 0 16px 0;\">");
            sb.Append("<a href=\"").Append(WebUtility.HtmlEncode(actionHref))
                .Append("\" style=\"display: inline-block; padding: 8px 16px; background-color: #2563eb; color: #ffffff; text-decoration: none; border-radius: 4px;\">");
            sb.Append("Open in DotNetCloud</a></p>");
        }

        sb.Append("<hr style=\"border: none; border-top: 1px solid #e5e7eb; margin: 24px 0 8px 0;\" />");
        sb.Append("<p style=\"font-size: 12px; color: #6b7280; margin: 0;\">Sent by DotNetCloud to administrator accounts.</p>");
        sb.Append("</div></body></html>");
        return sb.ToString();
    }

    private static string? BuildActionUrl(string? baseUrl, string? actionUrl)
    {
        if (string.IsNullOrWhiteSpace(actionUrl))
        {
            return null;
        }

        var trimmed = actionUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute)
            && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            return trimmed;
        }

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        return $"{baseUrl.TrimEnd('/')}/{trimmed.TrimStart('/')}";
    }
}
