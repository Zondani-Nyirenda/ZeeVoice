using System.Text.Json;
using ZeeVoice.Domain;

namespace ZeeVoice.Application.Agent.Tools;

/// <summary>
/// Phone tools run on the Android device, not the server. The server validates and audits, then returns a
/// <see cref="DeviceAction"/> that the app's Kotlin module executes with the matching Android API.
/// </summary>
public sealed class DeviceTool(ToolDefinition definition, string actionType, Func<JsonElement, string> describe) : ITool
{
    public ToolDefinition Definition { get; } = definition;

    public Task<ToolResult> ExecuteAsync(ToolContext context, JsonElement arguments)
    {
        var parameters = arguments.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText());
        var action = new DeviceAction(actionType, parameters, Definition.RequiresConfirmation);
        // Wording matters: the device has not done it yet, so the model must not claim it is done.
        return Task.FromResult(new ToolResult(true, $"Sent to the phone: {describe(arguments)}. The phone will report whether it worked.", action));
    }
}

public static class DeviceTools
{
    private static ToolDefinition Def(string name, string desc, RiskLevel risk, bool confirm, string[] perms, params ToolParameter[] ps) =>
        new(name, desc, ToolCategory.Phone, risk, ToolExecutionTarget.Device, ps, perms, confirm, AuditRequired: risk >= RiskLevel.Medium);

    private static string S(JsonElement a, string n) => a.GetString(n) ?? "";

    public static IEnumerable<ITool> All() =>
    [
        new DeviceTool(Def("MakeCall", "Place a phone call to a contact name or phone number.", RiskLevel.Medium, true, [],
                new ToolParameter("contact", "string", "Contact name as saved on the phone, or a phone number")),
            "call", a => $"call {S(a, "contact")}"),

        new DeviceTool(Def("SendMessage", "Prepare an SMS for the user to review and send. Never sends silently.", RiskLevel.Medium, true, [],
                new ToolParameter("contact", "string", "Contact name or phone number"),
                new ToolParameter("text", "string", "Message body")),
            "sms_compose", a => $"open a message to {S(a, "contact")}"),

        new DeviceTool(Def("OpenApplication", "Open an installed app by name.", RiskLevel.Low, false, [],
                new ToolParameter("appName", "string", "App name, e.g. WhatsApp, Camera, MTN MoMo")),
            "open_app", a => $"open {S(a, "appName")}"),

        new DeviceTool(Def("SetAlarm", "Set an alarm in the phone's clock app.", RiskLevel.Low, false, [],
                new ToolParameter("time", "string", "Local time in 24h HH:mm, e.g. 06:30"),
                new ToolParameter("label", "string", "Optional alarm label", Required: false),
                new ToolParameter("days", "string", "Optional repeat days, comma separated (MON,TUE...)", Required: false)),
            "set_alarm", a => $"set an alarm for {S(a, "time")}"),

        new DeviceTool(Def("CreateReminder", "Create a reminder notification at a date/time.", RiskLevel.Low, false, ["android.permission.POST_NOTIFICATIONS"],
                new ToolParameter("text", "string", "What to remind the user about"),
                new ToolParameter("dateTime", "string", "ISO-8601 local date-time, e.g. 2026-11-28T09:00")),
            "create_reminder", a => $"remind you to {S(a, "text")} at {S(a, "dateTime")}"),

        new DeviceTool(Def("CreateCalendarEvent", "Open the calendar with a pre-filled event for the user to save.", RiskLevel.Low, false, [],
                new ToolParameter("title", "string", "Event title"),
                new ToolParameter("start", "string", "ISO-8601 local start date-time"),
                new ToolParameter("end", "string", "ISO-8601 local end date-time", Required: false),
                new ToolParameter("location", "string", "Location", Required: false)),
            "calendar_event", a => $"create the event '{S(a, "title")}'"),

        new DeviceTool(Def("ReadNotifications", "Read the user's recent notifications aloud (only apps the user allowed).", RiskLevel.Medium, false, [],
                new ToolParameter("app", "string", "Optional app name to filter by", Required: false)),
            "read_notifications", _ => "read your recent notifications"),

        new DeviceTool(Def("CheckBattery", "Report battery level and charging state.", RiskLevel.Low, false, []),
            "battery_status", _ => "check the battery"),

        new DeviceTool(Def("OpenCamera", "Open the camera.", RiskLevel.Low, false, [],
                new ToolParameter("mode", "string", "photo or video", Required: false, Enum: ["photo", "video"])),
            "open_camera", _ => "open the camera"),

        new DeviceTool(Def("ToggleSetting", "Open or toggle a supported device setting.", RiskLevel.Low, false, [],
                new ToolParameter("setting", "string", "Setting to change", Enum: ["wifi", "bluetooth", "flashlight", "do_not_disturb", "brightness"]),
                new ToolParameter("state", "string", "Desired state", Required: false, Enum: ["on", "off", "open"])),
            "toggle_setting", a => $"change {S(a, "setting")}"),

        new DeviceTool(new ToolDefinition("SearchInternet", "Open a web search on the phone.", ToolCategory.General, RiskLevel.Low, ToolExecutionTarget.Device,
                [new ToolParameter("query", "string", "Search query")], [], false, false),
            "web_search", a => $"search for {S(a, "query")}"),
    ];
}
