using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace PhoneLink;

/// <summary>
/// Chế độ Admin: game như Honkai: Star Rail chạy quyền Admin, Windows chặn app thường gửi chuột/phím
/// hay chuyển cửa sổ sang nó. Gachimi tạo 2 tác vụ trong Task Scheduler (chạy quyền cao nhất) — chỉ hỏi UAC
/// một lần lúc bật; các lần sau mở Gachimi sẽ tự chạy qua tác vụ, không hỏi lại.
/// </summary>
static class Elevation
{
    public const string TaskShow = "Gachimi (Admin)";
    public const string TaskHidden = "Gachimi (Admin, nen)";

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    static int Schtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args)
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
            p.WaitForExit(10000);
            return p.ExitCode;
        }
        catch { return -1; }
    }

    /// <summary>Chạy Gachimi quyền Admin qua tác vụ đã tạo (không hỏi UAC). false nếu chưa có tác vụ.</summary>
    public static bool RunTask(bool minimized) => Schtasks($"/Run /TN \"{(minimized ? TaskHidden : TaskShow)}\"") == 0;

    /// <summary>Tạo tác vụ (cần đang chạy quyền Admin).</summary>
    public static bool CreateTasks()
    {
        var exe = Environment.ProcessPath!;
        return Create(TaskShow, exe, "--from-task") && Create(TaskHidden, exe, "--from-task --minimized");
    }

    public static void DeleteTasks()
    {
        Schtasks($"/Delete /TN \"{TaskShow}\" /F");
        Schtasks($"/Delete /TN \"{TaskHidden}\" /F");
    }

    static bool Create(string name, string exe, string args)
    {
        using var id = WindowsIdentity.GetCurrent();
        var sid = id.User!.Value;
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Gachimi — điều khiển máy tính bằng điện thoại (quyền Admin)</Description></RegistrationInfo>
              <Triggers />
              <Principals>
                <Principal id="Author">
                  <UserId>{sid}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exe)}</Command>
                  <Arguments>{SecurityElement.Escape(args)}</Arguments>
                  <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exe)!)}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
        var file = Path.Combine(Path.GetTempPath(), $"gachimi-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            return Schtasks($"/Create /TN \"{name}\" /XML \"{file}\" /F") == 0;
        }
        finally { try { File.Delete(file); } catch { } }
    }
}
