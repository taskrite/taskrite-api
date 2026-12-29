namespace TaskRite.Api.Infrastructure.SupportTickets;

public static class InteractiveTicketSlaSql
{
    // Correlated with st. Interactive-only callers must exclude mail tickets.
    // Deleted public replies still count: deleting content must not reset SLA history.
    public const string FirstResponseAt = @"(SELECT MIN(r.Created_At)
        FROM dbo.Support_Ticket_Responses r
        WHERE r.Ticket_ID=st.ID AND CHARINDEX('[[INTERNAL_NOTE]]',ISNULL(r.Content,'') COLLATE Latin1_General_100_CI_AS)=0 AND r.Created_By IS NOT NULL AND r.Created_By<>st.Created_By
          AND r.Created_At>=st.Created_At AND EXISTS (
            SELECT 1 FROM dbo.Support_Ticket_History h
            WHERE h.Ticket_ID=st.ID AND h.Action_Type='response_added'
              AND h.New_Value=CAST(r.ID AS varchar(32)) AND h.Actor_User_ID=r.Created_By
              AND (h.Field_Changed='public_agent_response' OR (
                h.Field_Changed='response' AND EXISTS (
                  SELECT 1 FROM dbo.Departments recipient
                  WHERE recipient.ID=st.To_Department AND recipient.Product_ID=st.Product_ID
                    AND NULLIF(LTRIM(RTRIM(h.Actor_Department)),'')=recipient.Name)))))";
}
