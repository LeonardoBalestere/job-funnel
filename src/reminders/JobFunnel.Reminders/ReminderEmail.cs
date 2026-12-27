using System.Globalization;
using System.Text;

namespace JobFunnel.Reminders;

/// <summary>
/// The email: one line per Opportunity due for a follow-up, with its company, its title, the days
/// since the last contact and a link that opens it on the board, in the owner's language.
/// </summary>
internal sealed record ReminderEmail(string Subject, string Text)
{
    public static ReminderEmail For(IReadOnlyList<DueOpportunity> due, string language, Uri board, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(due);
        ArgumentNullException.ThrowIfNull(board);
        var portuguese = language == "pt";
        var text = new StringBuilder();
        text.AppendLine(portuguese
            ? due.Count == 1 ? "Uma vaga pede follow-up:" : $"{due.Count} vagas pedem follow-up:"
            : due.Count == 1 ? "One job is due for a follow-up:" : $"{due.Count} jobs are due for a follow-up:");
        text.AppendLine();
        foreach (var opportunity in due.OrderBy(o => o.LastFollowUpAt ?? o.StatusEnteredAt))
        {
            // The last contact: the last follow-up, or else entering the current status (applying, an interview).
            var days = Math.Max(0, (int)(now - (opportunity.LastFollowUpAt ?? opportunity.StatusEnteredAt)).TotalDays);
            var since = portuguese
                ? days == 1 ? "1 dia sem contato" : $"{days} dias sem contato"
                : days == 1 ? "1 day since the last contact" : $"{days} days since the last contact";
            text.AppendLine(CultureInfo.InvariantCulture, $"- {opportunity.Company}: {opportunity.Title} ({since})");
            text.AppendLine(CultureInfo.InvariantCulture, $"  {OpenOnBoard(board, opportunity.Id)}");
        }

        text.AppendLine();
        text.AppendLine(portuguese
            ? "Registre o follow-up no quadro depois de escrever à empresa."
            : "Record the follow-up on the board once you have written to the company.");
        var subject = portuguese
            ? due.Count == 1 ? "Job Funnel: 1 follow-up pendente" : $"Job Funnel: {due.Count} follow-ups pendentes"
            : due.Count == 1 ? "Job Funnel: 1 follow-up due" : $"Job Funnel: {due.Count} follow-ups due";
        return new ReminderEmail(subject, text.ToString());
    }

    // The board opens an Opportunity named in ?open=.
    private static Uri OpenOnBoard(Uri board, Guid id) =>
        new UriBuilder(board) { Query = $"open={id}" }.Uri;
}
