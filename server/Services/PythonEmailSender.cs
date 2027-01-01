using System.Diagnostics;
using System.Text.Json;

namespace CampusSync.Api.Services;

public sealed class PythonEmailSender(IConfiguration configuration)
{
    public async Task SendVerificationCodeAsync(
        string recipient,
        string code,
        CancellationToken cancellationToken,
        bool passwordReset = false)
    {
        var configuredExecutable = configuration["Email:PythonExecutable"]
            ?? Environment.GetEnvironmentVariable("CAMPUSSYNC_PYTHON");
        var useWindowsPythonLauncher =
            string.IsNullOrWhiteSpace(configuredExecutable) && OperatingSystem.IsWindows();
        var executable = configuredExecutable
            ?? (useWindowsPythonLauncher ? "py" : "python");
        var host = configuration["Email:SmtpHost"]
            ?? configuration["CAMPUSSYNC_SMTP_HOST"]
            ?? "";
        var username = configuration["Email:SmtpUsername"]
            ?? configuration["CAMPUSSYNC_SMTP_USERNAME"]
            ?? "";
        var password = configuration["Email:SmtpPassword"]
            ?? configuration["CAMPUSSYNC_SMTP_PASSWORD"]
            ?? "";
        var scriptPath = Path.Combine(AppContext.BaseDirectory, "send_email.py");
        if (!File.Exists(scriptPath))
        {
            throw new FileNotFoundException("The Python email sender was not deployed.", scriptPath);
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (useWindowsPythonLauncher)
            startInfo.ArgumentList.Add("-3");
        startInfo.Environment["CAMPUSSYNC_SMTP_HOST"] = host;
        startInfo.Environment["CAMPUSSYNC_SMTP_USERNAME"] = username;
        startInfo.Environment["CAMPUSSYNC_SMTP_PASSWORD"] = password;
        startInfo.Environment["CAMPUSSYNC_SMTP_PORT"] =
            configuration["Email:SmtpPort"] ?? configuration["CAMPUSSYNC_SMTP_PORT"] ?? "587";
        startInfo.Environment["CAMPUSSYNC_SMTP_FROM"] =
            configuration["Email:SmtpFrom"] ?? configuration["CAMPUSSYNC_SMTP_FROM"] ?? username;
        startInfo.ArgumentList.Add(scriptPath);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("Could not start the Python email sender.");
        }

        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.StandardInput.WriteAsync(
            JsonSerializer.Serialize(new
            {
                to = recipient,
                code,
                purpose = passwordReset ? "password-reset" : "signup"
            }));
        process.StandardInput.Close();
        await process.WaitForExitAsync(cancellationToken);

        var error = await errorTask;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(error)
                    ? $"Email sender exited with code {process.ExitCode}."
                    : error.Trim());
        }

        _ = await outputTask;
    }
}
