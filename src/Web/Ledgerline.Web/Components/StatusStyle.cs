namespace Ledgerline.Web.Components;

/// <summary>Display only: the CSS classes of a status badge. A status this does not know is neutral; the text is always the API's own.</summary>
public static class StatusStyle
{
    public static string Badge(string status) => "badge " + status switch
    {
        "Completed" or "Captured" or "Active" or "Sent" => "badge-success",
        "Processing" or "Authorized" or "Capturing" or "Voiding" or "Compensating" or "ManualReview" or "Frozen" or "Pending" or "Running" => "badge-warning",
        "Failed" or "Rejected" => "badge-danger",
        _ => "badge-neutral"
    };
}
