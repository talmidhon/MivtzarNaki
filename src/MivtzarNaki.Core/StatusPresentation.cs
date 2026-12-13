namespace MivtzarNaki.Core;

public enum StatusTone { Success, Action, Attention, Error, Unknown }
public sealed record StatusRow(string Text, string Detail, StatusTone Tone, bool Action = false);
public sealed record StatusPresentation(StatusRow Computer, StatusRow Usb)
{
    public static StatusPresentation Create(DefenderStatus pc, Payload? usb, RemotePayload? server, string? localError = null)
    {
        StatusRow computer = localError is not null ? new("העדכון השמור פגום", "יש להכין את העדכון מחדש במחשב עם אינטרנט.", StatusTone.Error) :
            usb is null ? new("אין עדכון שמור", "יש להכין אותו במחשב עם אינטרנט.", StatusTone.Unknown) :
            pc.Running == false ? new("Defender כבוי", "יש לטפל בבעיה לפני עדכון המחשב.", StatusTone.Error) :
            pc.Version is null || pc.Running is null ? new("לא ניתן לקרוא את Defender", "לא ניתן לקבוע אם המחשב מעודכן.", StatusTone.Unknown) :
            usb.Version > pc.Version ? new("יש עדכון למחשב", "העדכון אומת ומוכן להתקנה.", StatusTone.Attention, true) :
            new("המחשב מעודכן", "אין צורך בהתקנת החבילה הזאת.", StatusTone.Success);
        StatusRow package = server is null ? new("אין קשר לשרת", "אפשר להמשיך עם חבילה מקומית תקינה.", StatusTone.Unknown) :
            server.Version is null ? new("הגרסה בשרת לא ידועה", "לא ניתן לקבוע אם נדרשת הורדה. אפשר לרענן מאוחר יותר.", StatusTone.Unknown) :
            usb is null || usb.Version < server.Version ? new(usb is null ? "יש להוריד עדכון" : "יש עדכון חדש", "ההורדה שומרת חבילת Defender להעברה למחשב אחר.", StatusTone.Attention, true) :
            new("העדכון השמור עדכני", "לפי המידע שהתקבל כעת מהשרת.", StatusTone.Success);
        return new(computer, package);
    }
}
