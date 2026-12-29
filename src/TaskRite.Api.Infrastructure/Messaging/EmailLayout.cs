namespace TaskRite.Api.Infrastructure.Messaging;

/// <summary>The frame every TaskRite e-mail shares: logo, white card and footer.</summary>
internal static class EmailLayout
{
    /// <summary>Puts ready-made HTML into the frame. The caller encodes every value it inserts.</summary>
    public static string Wrap(string title, string logoUrl, string contentHtml, string footer, int width = 600) => $@"
            <!DOCTYPE html>
            <html lang='en'>
            <head>
                <meta charset='UTF-8'>
                <meta http-equiv='Content-Type' content='text/html; charset=UTF-8'>
                <meta name='viewport' content='width=device-width, initial-scale=1.0'>
                <title>{title}</title>
            </head>
            <body style='margin:0; padding:0; background-color:#f3f4f6; font-family:Arial, Helvetica, sans-serif; color:#111827;'>
                <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='width:100%; background-color:#f3f4f6; margin:0; padding:32px 16px;'>
                    <tr>
                        <td align='center'>
                            <table role='presentation' width='100%' cellspacing='0' cellpadding='0' border='0' style='width:100%; max-width:{width}px; background-color:#ffffff; border:1px solid #e5e7eb; border-radius:12px; overflow:hidden;'>
                                <tr>
                                    <td style='padding:28px 32px; background-color:#ffffff; border-bottom:1px solid #e5e7eb;'>
                                        <img src='{logoUrl}' width='144' alt='TaskRite' style='display:block; width:144px; max-width:144px; height:auto; border:0; outline:none; text-decoration:none;' />
                                    </td>
                                </tr>
                                <tr>
                                    <td style='padding:32px;'>
{contentHtml}                                    </td>
                                </tr>
                                <tr>
                                    <td style='padding:20px 32px; background-color:#f9fafb; border-top:1px solid #e5e7eb;'>
                                        <p style='margin:0; font-size:12px; line-height:18px; color:#6b7280;'>{footer}</p>
                                    </td>
                                </tr>
                            </table>
                        </td>
                    </tr>
                </table>
            </body>
            </html>";
}
