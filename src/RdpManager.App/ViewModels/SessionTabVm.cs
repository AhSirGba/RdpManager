using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RdpManager.App.Services;

namespace RdpManager.App.ViewModels;

public enum SessionState
{
    Connecting,
    Connected,
    Reconnecting,
    Disconnected,
    Error,
}

/// <summary>一个已打开会话的标签（顶部标签栏的数据源）。</summary>
public sealed class SessionTabVm : ObservableObject
{
    private readonly string _endpoint;
    private string _title;
    private SessionState _state = SessionState.Connecting;
    private string? _message;
    private bool _isActive;

    public SessionTabVm(string profileId, string title, string endpoint, Brush colorBrush)
    {
        ProfileId = profileId;
        _title = title;
        _endpoint = endpoint;
        _colorBrush = colorBrush;
    }

    public string ProfileId { get; }

    private Brush _colorBrush;
    public Brush ColorBrush
    {
        get => _colorBrush;
        set => SetProperty(ref _colorBrush, value);
    }

    public string Title
    {
        get => _title;
        set
        {
            if (SetProperty(ref _title, value))
            {
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public SessionState State
    {
        get => _state;
        set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(nameof(StateText));
                OnPropertyChanged(nameof(StateBrush));
                OnPropertyChanged(nameof(IsConnecting));
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public string? Message
    {
        get => _message;
        set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(ToolTipText));
            }
        }
    }

    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    public bool IsConnecting => _state is SessionState.Connecting or SessionState.Reconnecting;

    public string StateText => _state switch
    {
        SessionState.Connecting => Loc.T("正在连接…"),
        SessionState.Connected => Loc.T("已连接"),
        SessionState.Reconnecting => Loc.T("正在重连…"),
        SessionState.Disconnected => Loc.T("已断开"),
        SessionState.Error => Loc.T("连接失败"),
        _ => "",
    };

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ToolTipText));
    }

    public Brush StateBrush => Palette.Brush(_state switch
    {
        SessionState.Connected => "#3DDC84",
        SessionState.Connecting or SessionState.Reconnecting => "#FFB224",
        SessionState.Error => "#E5484D",
        _ => "#8A94A6",
    });

    public string ToolTipText
    {
        get
        {
            var text = _title + "\n" + _endpoint + "\n状态：" + StateText;
            if (!string.IsNullOrEmpty(_message))
            {
                text += "\n" + _message;
            }

            return text + "\n按住标签拖动可调整顺序，双击可重命名，右键查看更多操作";
        }
    }
}
