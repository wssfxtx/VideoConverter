using System.Diagnostics;

namespace VideoConverter.Services;

public interface IProcessSuspendService
{
    bool SuspendProcess(Process process);
    bool ResumeProcess(Process process);
}
