# NetMetric örnekleri

.NET 10 SDK, Prometheus ve OpenTelemetry Collector Contrib gerekir. Örnekler Prometheus 3.17.0 ve Collector Contrib 0.167.0 ile doğrulanır.

Depo kökünde derle ve ilk metriği uçtan uca doğrula:

```sh
dotnet restore NetMetric.sln --locked-mode
dotnet build NetMetric.sln -c Release --no-restore
bash examples/smoke-test.sh
```

Test için Bash, curl ve Python 3 gerekir. `PROMETHEUS` ve `OTELCOL` ortam değişkenleri yerel binary yollarını seçer. Test süreçleri loopback üzerinde 5080, 9464, 14318 ve 19090 portlarını kullanır.

## Örnekleri ayrı çalıştırma

Collector ve Prometheus’u ayrı terminallerde başlat:

```sh
otelcol-contrib --config=examples/otel-collector.yml
prometheus --config.file=examples/prometheus.yml --web.listen-address=127.0.0.1:19090
```

| Örnek | Depo kökünde çalıştırma | İlk metrik |
|---|---|---|
| ASP.NET Core | `dotnet run --project examples/NetMetric.Examples.AspNetCore -- --urls http://127.0.0.1:5080` | `/metrics` scrape’i metrik üretir ve aynı batch’i Collector’a gönderir. |
| Worker | `dotnet run --project examples/NetMetric.Examples.Worker` | İlk iki saniyelik tick’te Collector’a gönderir. |
| Console | `dotnet run --project examples/NetMetric.Examples.Console` | Bir kez toplar ve gönderir. Teslimat hatasında çıkış kodu 1’dir. |

Prometheus arayüzünde `netmetric_example_up` sorgusunu çalıştır. Doğrudan scrape için `job="aspnetcore"`, Collector üzerinden gelen örnekler için `job="collector"` etiketini kullan. Collector serileri `service_name` ile ayrılır. Beklenen değer 1’dir.

Grafana'da [örnek dashboard'u](grafana/netmetric-example-dashboard.json) içe aktar ve Prometheus veri kaynağını seç. `prometheus.yml`, [örnek alarm kurallarını](prometheus-alerts.yml) otomatik yükler. Prometheus alarm durumlarını gösterir; e-posta veya başka bir bildirim kanalı için ayrıca Alertmanager yapılandır.

Örnekler varsayılan olarak `http://127.0.0.1:14318/v1/metrics` adresine OTLP/HTTP gönderir. Farklı bir alıcı için `NETMETRIC_OTLP_ENDPOINT` değerini ayarla.
