#include <windows.h>
#include <stdio.h>
#include <string.h>
#include "relay_ipc.h"

int relay_core_main(int argc, char **argv);
static HANDLE pipe = INVALID_HANDLE_VALUE;
static HANDLE stop_event;
static HANDLE finished_event;
static char last_error[1024];
static bool reported_exit;
static bool reported_ready;

static bool send_line(const char *text)
{
    DWORD written = 0;
    DWORD size = (DWORD)strlen(text);
    OVERLAPPED write = {0};
    write.hEvent = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!write.hEvent) return false;
    bool ok = WriteFile(pipe, text, size, &written, &write) ||
        (GetLastError() == ERROR_IO_PENDING && GetOverlappedResult(pipe, &write, &written, TRUE));
    CloseHandle(write.hEvent);
    return ok && written == size;
}

static DWORD WINAPI watch_pipe(void *unused)
{
    (void)unused;
    char command;
    DWORD read;
    // The only command is STOP. Losing the client also ends the capture.
    OVERLAPPED receive = {0};
    receive.hEvent = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (receive.hEvent)
    {
        if (!ReadFile(pipe, &command, sizeof(command), &read, &receive) && GetLastError() == ERROR_IO_PENDING)
            GetOverlappedResult(pipe, &receive, &read, TRUE);
        CloseHandle(receive.hEvent);
    }
    SetEvent(stop_event);
    if (WaitForSingleObject(finished_event, 5000) == WAIT_TIMEOUT) ExitProcess(0);
    return 0;
}

bool relay_should_stop(void)
{
    return stop_event && WaitForSingleObject(stop_event, 0) == WAIT_OBJECT_0;
}

void relay_ready(void)
{
    if (pipe != INVALID_HANDLE_VALUE && !reported_ready && !relay_should_stop())
    {
        reported_ready = true;
        if (!send_line("READY\n")) SetEvent(stop_event);
    }
}

void relay_remember_error(const char *format, va_list args)
{
    if (pipe != INVALID_HANDLE_VALUE) vsnprintf(last_error, sizeof(last_error), format, args);
}

void relay_report_exit(int code)
{
    if (pipe == INVALID_HANDLE_VALUE || reported_exit) return;
    reported_exit = true;
    if (relay_should_stop()) return;

    for (char *p = last_error; *p; ++p)
        if (*p == '\r' || *p == '\n') *p = ' ';
    char line[1200];
    if (*last_error) snprintf(line, sizeof(line), "Relay Engine (%d): %s\n", code, last_error);
    else snprintf(line, sizeof(line), "Relay Engine exited (%d)\n", code);
    send_line(line);
}

static bool connect_relay(const char *name)
{
    if (strlen(name) != 38 || strncmp(name, "Relay-", 6) ||
        strspn(name + 6, "0123456789abcdef") != 32) return false;

    char path[64];
    snprintf(path, sizeof(path), "\\\\.\\pipe\\%s", name);
    pipe = CreateFileA(path, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING,
                      FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, NULL);
    if (pipe == INVALID_HANDLE_VALUE) return false;
    stop_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    finished_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!stop_event || !finished_event) return false;

    HANDLE watcher = CreateThread(NULL, 0, watch_pipe, NULL, 0, NULL);
    if (!watcher) return false;
    CloseHandle(watcher);
    return true;
}

int main(int argc, char **argv)
{
    if (argc >= 3 && !strcmp(argv[1], "--relay-pipe"))
    {
        if (!connect_relay(argv[2])) return 2;
        HANDLE session = CreateMutexW(NULL, FALSE, L"Global\\RelayDesktop.Engine");
        if (!session || GetLastError() == ERROR_ALREADY_EXISTS)
        {
            send_line("Relay Engine is already running or could not acquire its session lock\n");
            return 3;
        }
        // Keep the mutex handle open for the entire process lifetime.
        argv[2] = argv[0];
        argc -= 2;
        argv += 2;
    }
    else if (argc >= 2 && !strcmp(argv[1], "--relay-check"))
        argv[1] = "--dry-run";
    else
        return 2;

    int code = relay_core_main(argc, argv);
    relay_report_exit(code);
    if (finished_event) SetEvent(finished_event);
    return code;
}
