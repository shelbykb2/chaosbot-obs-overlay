#include "runtime.hpp"
#include "site.hpp"
#include "discovery.hpp"
#include <obs-module.h>
#include <plugin-support.h>
#include <QCoreApplication>
#include <QFileInfo>
#include <QProcess>
#include <QDir>
#ifdef Q_OS_WIN
#include <windows.h>
#endif

namespace overlay {
static QProcess *process = nullptr;
#ifdef Q_OS_WIN
static HANDLE runtime_job = nullptr;

static void attach_job(qint64 pid)
{
	if (pid <= 0) return;
	if (!runtime_job) {
		runtime_job = CreateJobObjectW(nullptr, nullptr);
		if (runtime_job) {
			JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = {};
			info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
			if (!SetInformationJobObject(runtime_job, JobObjectExtendedLimitInformation, &info, sizeof(info))) {
				CloseHandle(runtime_job);
				runtime_job = nullptr;
			}
		}
	}
	if (!runtime_job) return;
	HANDLE child = OpenProcess(PROCESS_SET_QUOTA | PROCESS_TERMINATE, FALSE, static_cast<DWORD>(pid));
	if (child) {
		AssignProcessToJobObject(runtime_job, child);
		CloseHandle(child);
	}
}

static void close_job()
{
	if (runtime_job) {
		CloseHandle(runtime_job);
		runtime_job = nullptr;
	}
}
#endif

bool runtime_start()
{
	if (process && process->state() != QProcess::NotRunning) return true;
	delete process;
	process = nullptr;

	char *exe = obs_module_file("runtime/ChaosBot.Overlay.Runtime.exe");
	char *pages = obs_module_file("site");
	char *saved = obs_module_config_path("runtime-site");
	const QString program = QString::fromUtf8(exe ? exe : "");
	const QString folder = QString::fromUtf8(pages ? pages : "");
	const QString state = QString::fromUtf8(saved ? saved : "");
	bfree(exe);
	bfree(pages);
	bfree(saved);
	if (program.isEmpty() || folder.isEmpty() || state.isEmpty() || !QFileInfo::exists(program) ||
	    !QFileInfo::exists(folder + "/editor/index.html")) {
		obs_log(LOG_ERROR, "Overlay runtime or editor is missing. Reinstall the plugin.");
		return false;
	}
	process = new QProcess();
#ifdef Q_OS_WIN
	process->setCreateProcessArgumentsModifier(
		[](QProcess::CreateProcessArguments *args) { args->flags |= CREATE_NO_WINDOW; });
#endif
	process->setStandardOutputFile(QProcess::nullDevice());
	process->setStandardErrorFile(QProcess::nullDevice());
	// Deliver the session token on stdin instead of argv, and keep stdin open until shutdown so EOF signals clean exit.
	process->start(program, {"--site", state, "--companion-site", site_dir(), "--pages", folder, "--token-stdin",
				 "--parent", QString::number(QCoreApplication::applicationPid())});
	if (!process->waitForStarted(3000)) {
		obs_log(LOG_ERROR, "Overlay runtime could not start.");
		delete process;
		process = nullptr;
		return false;
	}
#ifdef Q_OS_WIN
	attach_job(process->processId());
#endif
	const QByteArray tokenLine = session_token() + "\n";
	if (process->write(tokenLine) != tokenLine.size() || !process->waitForBytesWritten(2000)) {
		obs_log(LOG_ERROR, "Overlay runtime could not receive its session token.");
		runtime_stop();
		return false;
	}
	obs_log(LOG_INFO, "standalone runtime started");
	return true;
}

void runtime_stop()
{
	if (!process) {
#ifdef Q_OS_WIN
		close_job();
#endif
		return;
	}
	// Closing stdin EOF asks the runtime to stop gracefully without needing a console window.
	process->closeWriteChannel();
	if (!process->waitForFinished(2000)) {
		process->kill();
		process->waitForFinished(2000);
	}
	delete process;
	process = nullptr;
#ifdef Q_OS_WIN
	close_job();
#endif
}
} // namespace overlay
