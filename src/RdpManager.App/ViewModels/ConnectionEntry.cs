using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using RdpManager.App.Services;

namespace RdpManager.App.ViewModels;

/// <summary>左侧连接列表中的一条展示项。</summary>
public sealed class ConnectionEntry : ObservableObject
{
    private bool _isOpen;
    private bool _isActive;
    private Brush _stateBrush = Palette.Brush("#8A94A6");
    private string _stateText = "";

    public string Id { get; init; } = "";

    public string Name { get; init; } = "";

    public string Detail { get; init; } = "";

    public string Endpoint { get; init; } = "";

    public string Initial { get; init; } = "";

    public Brush ColorBrush { get; init; } = Palette.Brush(null);

    public bool HasPassword { get; init; }

    /// <summary>该连接是否已有备注内容（用于备注按钮高亮）。</summary>
    public bool HasNotes { get; init; }

    public string NoteTip => Loc.T(HasNotes ? "查看 / 编辑备注（已有内容）" : "添加备注，记录每天的重要事项");

    public bool Enabled { get; init; } = true;

    public string PasswordMark => Loc.T(HasPassword ? "已保存密码" : "未保存密码");

    /// <summary>该连接当前是否已开机（存在对应的已打开会话标签）。</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => SetProperty(ref _isOpen, value);
    }

    /// <summary>该连接是否对应顶部标签栏中当前激活的标签。</summary>
    public bool IsActive
    {
        get => _isActive;
        set => SetProperty(ref _isActive, value);
    }

    /// <summary>已打开会话的状态颜色（与顶部标签栏的状态圆点一致）。</summary>
    public Brush StateBrush
    {
        get => _stateBrush;
        set => SetProperty(ref _stateBrush, value);
    }

    /// <summary>已打开会话的状态文字，用作提示。</summary>
    public string StateText
    {
        get => _stateText;
        set => SetProperty(ref _stateText, value);
    }
}
