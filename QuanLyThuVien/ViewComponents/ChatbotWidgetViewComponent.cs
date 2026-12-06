using Microsoft.AspNetCore.Mvc;
using QuanLyThuVien.Models.ViewModels;
using QuanLyThuVien.Services.Ai;

namespace QuanLyThuVien.ViewComponents;

public class ChatbotWidgetViewComponent : ViewComponent
{
    private readonly IChatbotRuntimeState _runtimeState;

    public ChatbotWidgetViewComponent(IChatbotRuntimeState runtimeState)
    {
        _runtimeState = runtimeState;
    }

    public IViewComponentResult Invoke()
    {
        var model = new ChatbotWidgetViewModel
        {
            IsEnabled = _runtimeState.IsEnabled,
            MaintenanceMessage = _runtimeState.MaintenanceMessage,
            QuickReplyGroups = ChatbotQuickReplies.Groups
        };
        return View(model);
    }
}
