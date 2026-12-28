# Güvenlik · Security

**Türkçe.** Güvenlik düzeltmeleri yalnızca [son sürüme](https://github.com/MihrimatriX/ffmpeg-batch-gui/releases/latest) gelir. Bir açık bulduysanız herkese açık bir “issue” yerine [özel bildirim formunu](https://github.com/MihrimatriX/ffmpeg-batch-gui/security/advisories/new) kullanın; sürümü, adımları ve etkisini yazmanız yeterlidir.

**English.** Security fixes go to the [latest version](https://github.com/MihrimatriX/ffmpeg-batch-gui/releases/latest) only. If you find a vulnerability, please use the [private report form](https://github.com/MihrimatriX/ffmpeg-batch-gui/security/advisories/new) instead of a public issue, with the version, the steps and the impact.

## Uygulamanın ağ bağlantıları · Network connections

| Ne zaman · When | Nereye · Where | Denetim · Check |
|---|---|---|
| Açılışta ve günde bir kez (kapatılabilir) · At startup and once a day (can be turned off) | Bu deponun yayınları · This repository's releases | HTTPS, SHA-256 (zorunlu · required) |
| “FFmpeg'i indir” düğmesi · The “Download FFmpeg” button | [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) | HTTPS, SHA-256 (liste alınabilirse · when the list is available) |

FFmpeg'in kendi açıkları FFmpeg projesine bildirilir · Vulnerabilities in FFmpeg itself go to the [FFmpeg project](https://ffmpeg.org/security.html).
