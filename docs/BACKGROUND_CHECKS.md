# Optional Windows background checks

The installed application can register two per-user Task Scheduler tasks, one for
RSS and one for podcasts. The setting is **off by default**. Selecting a manual
interval removes that kind's task; turning the option off removes both. Setup
does not create tasks. Uninstall asks the installed executable to remove only
tasks whose owner marker, user SID, command and arguments match this installation.
User settings and subscriptions remain outside the installation directory.

The same independent intervals as foreground checks are supported, from one minute
to twelve hours. Windows must be awake, online, and the user must be signed in.
These are ordinary least-privilege interactive-user tasks: no password is stored,
no administrator permission is requested, and no wake timer or security exception
is installed. Windows may defer checks; this is not a real-time delivery guarantee.
The worker cooperatively cancels after five minutes and never forcibly terminates
the reader. Failed delivery is not acknowledged, allowing a later retry.

Each task runs the exact installed `ARSS.exe --background-check rss` or
`--background-check podcast`, without a command shell. Development/publish-folder
executables cannot create the tasks. The worker opens no window and rechecks the
saved opt-in and interval before delivery. A running reader normally suppresses
the worker; a cross-process per-kind lease covers fetch, publish and checkpoint
acknowledgement during launch/close races. Selecting a notification opens the same
normal RSS browser destination or podcast reader as foreground notifications.

Offline tests cover opt-in/manual policy, all intervals, least-privilege XML,
argument/path validation, task ownership checks, transaction exclusion,
cancellation and failed-delivery retry. They never register tasks in the actual
user account and do not constitute an end-to-end scheduled-notification pass.
`scripts/verify-background-task-schema.ps1` additionally validates all forty
ordinary/voice/kind/interval XML definitions against Windows Task Scheduler using its explicit
`TASK_VALIDATE_ONLY` flag, then verifies that no validation task was registered.
`scripts/verify-background-task-error-handling.ps1` guards the production catch
filter and performs a real, read-only C# dynamic COM lookup of a nonexistent task.
Current .NET maps its `0x80070002` HRESULT to `FileNotFoundException`, so absence
must be handled by that HRESULT rather than by requiring `COMException`. Other
errors are not suppressed. This probe never creates or changes a task.
Windows may omit schema-default `RunLevel=LeastPrivilege` and `Enabled=true`
elements when returning a registered task's XML. Ownership and schedule comparisons
accept those omissions but reject explicitly elevated, disabled or unknown values;
they also compare repetition durations semantically so `PT60M` and `PT1H` match.
Regression tests cover the normalized XML without weakening the user, owner,
executable-path or argument checks.
Once delivery succeeds, checkpoint acknowledgement uses an independent bounded
ten-second token even if application shutdown has canceled the fetch token.

Voice monitoring is a separate opt-in with two additional, separately owned
`--background-voice-check` tasks. It does not register app notifications or reuse
their checkpoint state. Disabling ordinary background checks does not disable
voice background checks, or vice versa. Uninstall removes both sets only after
verifying each task's distinct owner and exact arguments. See [voice alerts](VOICE_ALERTS.md).

Primary platform references:

- [Task Scheduler repetition interval](https://learn.microsoft.com/en-us/windows/win32/taskschd/repetitionpattern-interval)
- [TaskFolder.RegisterTask](https://learn.microsoft.com/en-us/windows/win32/taskschd/taskfolder-registertask)
- [Task Scheduler XML schema](https://learn.microsoft.com/en-us/windows/win32/taskschd/task-scheduler-schema)
