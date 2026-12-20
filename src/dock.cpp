// "Overlay" dock: hosts the local editor inside an OBS CEF panel once the runtime is ready.
#include "dock.hpp"
#include "discovery.hpp"
#include "../third_party/browser-panel.hpp"
#include <obs-module.h>
#include <obs-frontend-api.h>
#include <plugin-support.h>
#include <QLabel>
#include <QNetworkAccessManager>
#include <QNetworkProxy>
#include <QNetworkReply>
#include <QNetworkRequest>
#include <QPointer>
#include <QTimer>
#include <QVBoxLayout>
#include <QWidget>
#include <memory>

namespace overlay {
void add_status_dock()
{
	auto *root = new QWidget();
	auto *lay = new QVBoxLayout(root);
	lay->setContentsMargins(8, 8, 8, 8);
	root->setMinimumSize(400, 360);
	QPointer<QLabel> status = new QLabel("Starting your overlay editor…", root);
	lay->addWidget(status);
	auto *timer = new QTimer(root);
	timer->setSingleShot(true);
	auto *net = new QNetworkAccessManager(root);
	net->setProxy(QNetworkProxy::NoProxy);
	auto initialized = std::make_shared<bool>(false);

	QObject::connect(timer, &QTimer::timeout, root, [root, lay, status, timer, net, initialized] {
		if (*initialized) return;
		QNetworkRequest request(QUrl("http://127.0.0.1:5261/health"));
		request.setTransferTimeout(1000);
		auto *reply = net->get(request);
		QObject::connect(reply, &QNetworkReply::finished, root, [root, lay, status, timer, reply, initialized] {
			const bool ready = reply->error() == QNetworkReply::NoError;
			reply->deleteLater();
			if (*initialized) return;
			if (!ready) {
				if (status)
					status->setText("Waiting for the overlay service. If this persists, reinstall the plugin.");
				timer->start(500);
				return;
			}
			if (obs_browser_qcef_version() < 1) {
				if (status)
					status->setText("The OBS Browser component is required. Reinstall OBS with Browser support.");
				return;
			}
			std::unique_ptr<QCef> cef(obs_browser_init_panel());
			if (!cef || !cef->init_browser()) {
				if (status)
					status->setText("The OBS Browser component is required. Reinstall OBS with Browser support.");
				return;
			}
			char *cookiePath = obs_module_config_path("browser");
			std::unique_ptr<QCefCookieManager> cookies(cef->create_cookie_manager(cookiePath ? cookiePath : "", false));
			bfree(cookiePath);
			const std::string url = (QByteArray("http://127.0.0.1:5261/editor/?token=") + session_token()).toStdString();
			auto *browser = cef->create_widget(root, url, cookies.get());
			if (!browser) {
				if (status) status->setText("OBS could not open the overlay editor.");
				return;
			}
			*initialized = true;
			browser->allowAllPopups(false);
			QCef *rawCef = cef.release();
			QCefCookieManager *rawCookies = cookies.release();
			QPointer<QCefWidget> browserPtr(browser);
			QObject::connect(root, &QObject::destroyed, [browserPtr, rawCookies, rawCef] {
				if (browserPtr) browserPtr->closeBrowser();
				delete rawCookies;
				delete rawCef;
			});
			if (status) {
				lay->removeWidget(status);
				status->deleteLater();
			}
			lay->setContentsMargins(0, 0, 0, 0);
			lay->addWidget(browser);
		});
	});
	timer->start(100);

	const bool ok = obs_frontend_add_dock_by_id("chaosbot-overlay-status", "Overlay", root);
	obs_log(LOG_INFO, "dock added: %s", ok ? "yes" : "no");
	if (!ok) delete root;
}
} // namespace overlay
