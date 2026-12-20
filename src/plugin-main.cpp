// ChaosBot Overlay plugin entry. One file per concern: http-server, site, sync, discovery, mirror, dock.
#include <obs-module.h>
#include <obs-frontend-api.h>
#include <plugin-support.h>
#include "discovery.hpp"
#include "dock.hpp"
#include "http-server.hpp"
#include "mirror.hpp"
#include "runtime.hpp"
#include "schedule.hpp"
#ifdef _WIN32
#include <windows.h>
static HANDLE running_mutex = nullptr;
#endif

OBS_DECLARE_MODULE()
OBS_MODULE_USE_DEFAULT_LOCALE(PLUGIN_NAME, "en-US")

static bool g_serving = false;
static bool g_dock_added = false;

static void stop_services(bool remove_dock, bool stop_mirror)
{
	overlay::schedule_stop();
	if (remove_dock && g_dock_added) {
		obs_frontend_remove_dock("chaosbot-overlay-status");
		g_dock_added = false;
	}
	if (g_serving) {
		overlay::remove_discovery();
		if (stop_mirror) overlay::mirror_stop();
		overlay::runtime_stop();
		overlay::stop_http_server();
		g_serving = false;
	}
}

static void on_frontend_event(enum obs_frontend_event event, void *)
{
	// Qt and the main window are only ready once OBS finished loading.
	if (event == OBS_FRONTEND_EVENT_FINISHED_LOADING) {
		g_serving = overlay::start_http_server();
		if (g_serving) {
			overlay::schedule_start();
			overlay::write_discovery(overlay::kPluginPort, overlay::schedule_running());
			if (!overlay::runtime_start())
				obs_log(LOG_WARNING, "overlay runtime did not start; dock will report waiting state");
			overlay::mirror_start();
			overlay::add_status_dock();
			g_dock_added = true;
		}
	} else if (event == OBS_FRONTEND_EVENT_EXIT) {
		stop_services(true, true);
	}
}

bool obs_module_load(void)
{
#ifdef _WIN32
	running_mutex = CreateMutexW(nullptr, FALSE, L"ChaosBotOBSOverlayRunning");
#endif
	obs_log(LOG_INFO, "loaded (plugin %s, OBS %s)", PLUGIN_VERSION, obs_get_version_string());
	obs_frontend_add_event_callback(on_frontend_event, nullptr);
	return true;
}

void obs_module_unload(void)
{
	obs_frontend_remove_event_callback(on_frontend_event, nullptr);
	// If OBS exits without firing OBS_FRONTEND_EVENT_EXIT, graphics may already be torn down.
	stop_services(true, false);
#ifdef _WIN32
	if (running_mutex) {
		CloseHandle(running_mutex);
		running_mutex = nullptr;
	}
#endif
	obs_log(LOG_INFO, "unloaded");
}
