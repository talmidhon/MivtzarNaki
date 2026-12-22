namespace MivtzarNaki.Core;

public enum StatusTone { Success, Action, Attention, Error, Unknown }
public sealed record StatusRow(string Text, string Detail, StatusTone Tone, bool Action = false);
public sealed record StatusPresentation(StatusRow Computer, StatusRow Usb)
{
    public static StatusPresentation Create(DefenderStatus pc, Payload? usb, RemotePayload? server, string? localError = null)
    {
        StatusRow computer = localError is not null ? new(Say("status.damaged"), Say("status.damaged.detail"), StatusTone.Error) :
            usb is null ? new(Say("status.none"), Say("status.none.detail"), StatusTone.Unknown) :
            pc.Running == false ? new(Say("status.off"), Say("status.off.detail"), StatusTone.Error) :
            pc.Version is null || pc.Running is null ? new(Say("status.unreadable"), Say("status.unreadable.detail"), StatusTone.Unknown) :
            usb.Version > pc.Version ? new(Say("status.ready"), Say("status.ready.detail"), StatusTone.Attention, true) :
            new(Say("status.current"), Say("status.current.detail"), StatusTone.Success);
        StatusRow package = server is null ? new(Say("status.offline"), Say("status.offline.detail"), StatusTone.Unknown) :
            server.Version is null ? new(Say("status.server"), Say("status.server.detail"), StatusTone.Unknown) :
            usb is null || usb.Version < server.Version ? new(usb is null ? Say("status.download") : Say("status.newer"), Say("status.download.detail"), StatusTone.Attention, true) :
            new(Say("status.saved"), Say("status.saved.detail"), StatusTone.Success);
        return new(computer, package);
    }
}
