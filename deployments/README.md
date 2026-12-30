# Настройки установок

В [compose.yaml](compose.yaml) объединены PostgreSQL, API и фронтенд. Для локальной проверки без шлюза фронтенд слушает `127.0.0.1:18420`. При подключении [шлюза](gateway/README.md) этот порт фронтенда снимается. Список файлов Compose и параметры установки задаются в серверном `.env` по [примеру](.env.example). При обновлении сохраните имя проекта и пароль базы.

API и коллекторы автоматически обновляют схему подключённой TrackNet-БД перед запуском.
Для старой базы сначала восстановить дамп в PostgreSQL 17; SQL вручную применять не нужно.
[Журнал версий, права и проверка миграций](../docs/database-migrations.md).

GPS-область настраивается двумя углами в `.env`. Готовые фрагменты для nav и
Киевводоканала: `gps-nav.env.example`, `gps-kvk.env.example`.
Передача в Compose и хранение недостоверных GPS: [gps-quality](../docs/gps-quality.md).

Один AppHost и одни образы обслуживают все установки. Для нового клиента
скопировать `example.json`, задать уникальное `Name` и изменить `Settings`.
Пример не является настройкой реально существующего клиента.

`defaults.json` содержит общие значения. Профиль переопределяет только отличия.
`nav.json` содержит подтверждённые параметры nav.in.ua. Имена/настройки остальных
трёх установок пока не предоставлены — их профили не выдумываем.

Из корня репозитория (PowerShell 7):

```powershell
# Подготовить Compose с GHCR :last, без локальной сборки и запуска:
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json

# Явно собрать локальные образы (например, для экспорта без реестра):
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json -BuildImages

# Изменить настройки, используя уже собранные образы:
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json `
    -ReuseImagesFrom ./outputs/nav-20261207/.env.production

# Сгенерировать только YAML и шаблон .env, без готовых образов:
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json -PublishOnly

# Упаковать готовый результат для переноса без реестра:
./scripts/Export-ComposeBundle.ps1 -ComposeDirectory ./outputs/compose/nav
```

Результат — `outputs/compose/<Name>/docker-compose.yaml` и `.env.<Name>`.
По умолчанию `Images.Repository=ghcr.io/svdgrey/tracknet`, `Images.Tag=last`.
Сервисам TrackNet назначается `pull_policy: always`: при `up -d` Compose скачивает
актуальный `last`. Самостоятельно работающие контейнеры не обновляются до команды
Compose. Версии PostgreSQL, OSRM и Nominatim берутся из прежних настроек.
Для другого реестра/версии переопределить `Settings.Images` в профиле.

У каждого TCP-коллектора два независимых лимита. `Collectors.MaxConnections` задаёт
число одновременно обслуживаемых сессий, `Collectors.Backlog` задаёт размер очереди
подключений в ОС (ОС может ограничить его дополнительно). Оба значения по умолчанию
равны 1024 и должны быть положительными целыми числами. В профиле генерации они
находятся в `Settings.Collectors`. Для `compose.collectors.yaml` задайте
`RECEIVER_MAX_CONNECTIONS` и `RECEIVER_BACKLOG` в `.env`, для отдельного процесса
используйте `Receiver__MaxConnections` и `Receiver__Backlog`. После изменения
пересоздайте контейнер коллектора и проверьте значения в строке `receiver listening`.

`Collectors.CreatePartitions=true` по умолчанию: при первом пакете за новый месяц
коллекторы создают секцию, индекс и правило. У пользователя БД должны быть DDL-права;
явное false в профиле отключает создание. Существующие секции не изменяются.
Это относится к GPS. Отдельный [Automate 1.9](../docs/automate-collector.md)
включается через `Collectors.Automate.Enabled=true`, требует собственной
`DeviceTimeZone` и использует TCP `Port=5031`. Он не создаёт GPS-секции.
`WireProfile=V2p` или `Specification` выбирается явно; `OutputControlModels=[]`
по умолчанию запрещает команды выходов. В `nav.json` Automate не включён.
Режим `PublishOnly` создаёт только YAML/шаблон `.env`, он не является готовым
комплектом запуска. Старый `Prepare-NavCompose.ps1` оставлен коротким вызовом
общего скрипта; настроек клиента внутри него больше нет.

## Секреты

Отдельный `deployments/<Name>.secrets.json` игнорируется Git. В нём только
`Parameters` и `ConnectionStrings`. Для встроенных сервисов отсутствующие пароли
создаются один раз и сохраняются; повторная подготовка не меняет их. Можно задать
другой путь через `-SecretsFile`. Для уже работающей установки сначала перенести
её реальные пароли, а не генерировать новые. Существующие секреты nav перенесены
из предыдущего комплекта без изменения значений.

Пример для внешней БД и внешнего Keycloak (значения здесь — только образцы):

```json
{
  "Parameters": {
    "identity-client-secret": "REPLACE",
    "identity-management-secret": "REPLACE"
  },
  "ConnectionStrings": {
    "tracknet": "Host=db;Database=tracknet;Username=tracknet;Password=REPLACE"
  }
}
```

В обычном профиле при этом задать `Database.UseContainer=false`,
`Identity.UseContainer=false`, `Parameters.auth-authority` и `public-origin`.
Временная итоговая конфигурация AppHost с секретами находится в
`.local/deployments/<Name>/apphost.json`, также вне Git. Настройки применяются
только при публикации; локальная разработка не переключается на клиентскую БД.

## Версии и обновления

`Name` одновременно задаёт окружение Aspire и постоянное имя проекта Compose.
Не менять его после первого запуска: от него зависят имена обычных Docker volumes.
`Geocoding.ExternalVolumeName` задаёт точное существующее имя без префикса проекта.
Относительные bind-пути считаются от YAML на сервере.

`ReuseImagesFrom` читает из исходного env только `*_IMAGE` и `*_PORT` (внутренние
порты образов), а не пароли/домен другой установки. Публичные порты берутся из
текущего профиля. Если в исходном релизе нет нужного коллектора, скрипт завершится
с ошибкой: этот образ нужно собрать/добавить в релиз. Локальное наличие образов
не требуется для генерации из релиза, но требуется для их экспорта в архив.

GitHub workflow публикует восемь образов в GHCR и общий `images.env` со ссылками
по digest. Для фиксации или отката передавать его в `-ReuseImagesFrom`:
этот явный режим имеет приоритет над `Images.Tag=last`.
Доступ к SDK, скачивание манифеста и обновление — [инструкция](../docs/container-images.md).
Хранятся пять последних релизов и версий образов; более старые автоматически очищаются.

На сервере после доставки YAML/env и загрузки образов (или публикации в реестр):

```sh
docker compose --env-file .env.nav config --quiet
# Только для образов, доступных в реестре:
docker compose --env-file .env.nav pull
docker compose --env-file .env.nav up -d
docker compose --env-file .env.nav ps
```

Для локальных образов (`-BuildImages`) вместо `pull` использовать `docker load` из архива.
При переносе уже работающей установки сохранить прежнее имя проекта/volumes или
явно спланировать их перенос. Смена домена Keycloak и обновления схемы БД требуют
отдельных действий; `up -d` не мигрирует автоматически старые данные и учётные записи.

Проверка изоляции конфигураций (без запуска контейнеров):

```powershell
./scripts/Test-DeploymentConfiguration.ps1 -ImagesFile ./outputs/nav-20261207/.env.production
```
