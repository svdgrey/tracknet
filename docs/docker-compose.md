# Сборка Docker Compose

AppHost регистрирует `AddDockerComposeEnvironment("compose")` через
`Aspire.Hosting.Docker` 17.0.1. Именно имя `compose` создаёт шаг
`prepare-compose`; без этой интеграции CLI сообщает `Step not found`.
Обновление CLI само по себе не добавляет этот шаг.

В режиме публикации AppHost отключает повторное использование дочерних процессов
MSBuild (`MSBUILDDISABLENODEREUSE=1`, `DOTNET_CLI_USE_MSBUILD_SERVER=0`). Это обход
наблюдаемого сбоя .NET SDK 11.0.100: `CreateNewImage` может обратиться к уже удалённому
временному каталогу слоя при повторной сборке. Локальный `aspire run` не меняется.

## Подготовка

Для нескольких установок использовать общий скрипт и отдельные профили:

```powershell
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json
```

Общие значения — `deployments/defaults.json`, отличия клиента — `<Name>.json`,
секреты — отдельный игнорируемый `<Name>.secrets.json`. Результат —
`outputs/compose/<Name>`, окружение Aspire и имя проекта Compose совпадают с `Name`.
Добавление установки не требует правок `Program.cs`. Подробности, повторное
использование образов и порядок обновления — [deployments/README.md](../deployments/README.md).
С 08.12.2026 этот скрипт по умолчанию использует опубликованные GHCR-образы `:last`
с `pull_policy: always` для сервисов TrackNet. Локальная сборка выполняется только
с флагом `-BuildImages`; `-ReuseImagesFrom` фиксирует образы из выбранного релиза.
Подробнее о публикации и очистке старых версий — [container-images.md](container-images.md).
Прямые команды Aspire ниже оставлены для диагностики/ручной конфигурации;
они сами по себе не выбирают профиль клиента.

Нужны .NET 11 SDK, Aspire CLI, Docker с Linux-контейнерами и доступ к
[NuGet-пакетам SDK](device-sdk.md). Backend собирается средствами .NET SDK на
машине сборки; NuGet использует пользовательские credentials. PAT не передаётся
в Dockerfile и не должен попадать в образ или Compose.

```powershell
cd D:\work-now\tracknet\backend\TrackNet.AppHost

# Только проверить зарегистрированные шаги:
aspire do --list-steps --environment production

# Compose и шаблон параметров, без сборки образов:
aspire publish --environment production

# Собрать образы и подготовить Compose; контейнеры приложения не запускаются:
aspire do prepare-compose --environment production
```

По умолчанию результат находится в `aspire-output` относительно текущей папки.
Другой каталог задаётся `--output-path`. Каталоги `aspire-output` игнорируются Git:
`.env.production` содержит заполненные секреты, его нельзя коммитить.
`docker-compose.yaml` использует placeholders параметров.

При подготовке Aspire запрашивает недостающие параметры:

| Параметр | Значение |
| --- | --- |
| `tracknet` | Только при `Database__UseContainer=false`: строка подключения к внешней БД, доступной **из контейнеров** |
| `postgres-password` | Генерируется автоматически для PostgreSQL TrackNet; сохранять вместе с каталогом данных |
| `public-origin` | Публичный HTTPS адрес TrackNet без пути и завершающего `/`, например `https://tracknet.example.com` |
| `identity-client-secret` | Генерируется автоматически для OIDC-клиента `tracknet-web` |
| `identity-management-secret` | Генерируется автоматически для service account клиента `tracknet-management` |
| `identity-admin-password` | Генерируется автоматически; пароль начального администратора Keycloak `admin` |
| `identity-db-password` | Генерируется автоматически для отдельной PostgreSQL учётных записей |
| `collector-connection-key` | Генерируется автоматически, общий секрет API и коллекторов |

Можно использовать `Parameters:<имя>` в конфигурации AppHost или переменные
`Parameters__<имя>` вместо интерактивного ввода. Пароли не писать в команды,
попадающие в историю терминала. Для внешней БД также поддерживается
`ConnectionStrings__tracknet`. `localhost` в контейнере означает сам контейнер,
а не Docker-хост или другой сервер.

По умолчанию Compose включает **production Keycloak** (`start --optimized`) и
отдельную PostgreSQL `identity-db` с постоянным volume. Keycloak доступен через
Nginx по `/identity` на том же публичном домене. `auth-authority` вычисляется как
`<public-origin>/identity/realms/tracknet` и больше не запрашивается.
HTTP-порты Keycloak и его БД не публикуются на хост; TLS завершается на внешнем
reverse proxy перед frontend. Он должен передавать исходный путь, включая `/identity`.

Образ `identity` содержит realm и старую тему входа. При первой инициализации
импортируются `tracknet-web`, `tracknet-management`, его ограниченные роли
`manage-users`, `view-users`, `query-users` и профиль с admin-only `tracknet_user_id`.
Callback/logout URL подставляются из `public-origin`. Внешний домен должен быть
доступен также из API-контейнера для OIDC metadata/token и Admin API.

Обычные пользователи и их пароли **не копируются из legacy-БД автоматически**.
Начальный `admin` — администратор Keycloak, а не созданный пользователь TrackNet.
Для переноса всех пользователей из восстановленной старой БД выполните
[production import](legacy-user-import.md): `python3 import_legacy_users.py`
для проверки, затем `python3 import_legacy_users.py --apply` из папки Compose.
Не запускать development-import против production. Старый локальный H2 volume
тоже не переносится автоматически.

Секреты нужно сохранять вместе с постоянным volume. При повторном старте Keycloak
пропускает уже существующий realm: изменение env не меняет секреты клиентов или
redirect URI в существующей БД. При смене домена/секретов их нужно согласованно
обновить через Admin API/консоль, сохраняя учётные записи.

Если нужен внешний провайдер, задать `Identity__UseContainer=false`: тогда вновь
запрашиваются `auth-authority`, `identity-client-secret`, `identity-management-secret`,
а сервисы `identity`/`identity-db` не добавляются.

## Что публикуется

- API и включённые коллекторы — отдельные .NET Linux-образы.
- Keycloak — отдельный образ `identity/Dockerfile`; realm/theme переносятся с
  образом, без bind-mount исходников с машины разработчика.
- Frontend — `frontend/Dockerfile`: `npm ci`, production Angular build,
  статические файлы в Nginx. SPA fallback поддерживает прямые ссылки на страницы.
  `/api`, `/signin-oidc`, `/signout-callback-oidc` проксируются на API той же сети.
- Frontend опубликован на порту `4200`; изменить через `Frontend__Port` в AppHost.
  Для production перед ним нужен HTTPS reverse proxy.
- Коллекторы внутри контейнеров слушают `0.0.0.0`; их TCP-порты публикуются
  наружу, HTTP-эндпоинты состояния остаются внутри сети Compose.
  Локальный `aspire run` сохраняет loopback и Angular dev server.
- Dashboard в Compose отключён; локальный Aspire dashboard остаётся доступен.

Коллекторы включаются **до подготовки Compose**:

```powershell
$env:Collectors__VitexProto2__Enabled = 'true'
$env:Collectors__Teltonika__Enabled = 'true'
$env:Collectors__VitexLegacy__Enabled = 'true'
$env:Collectors__Gl200__Enabled = 'true'
# Указать подтверждённый часовой пояс timestamp старой БД:
$env:Collectors__LegacyTimeZone = 'Europe/Kyiv'
```

По умолчанию TCP-порты: 5028, 5027, 5029 и 5030 соответственно. Параметры
`Collectors:<протокол>:Port` меняют их. Не выбирать часовой пояс по местоположению
сервера: он должен соответствовать сохранённым legacy-данным.

В Compose **по умолчанию включён PostgreSQL 17** для TrackNet. Данные хранятся
в `./data` рядом с `docker-compose.yaml` на Docker-хосте:

```yaml
volumes:
  - type: bind
    source: ./data
    target: /var/lib/postgresql/data
```

Путь разрешает Docker Compose относительно YAML, а не папки, из которой вызвана
команда. Например, для `aspire-output/docker-compose.yaml` это `aspire-output/data`.
При первом запуске PostgreSQL инициализирует пустой каталог и создаёт БД `tracknet`
(имя можно задать через `Database__Name` перед подготовкой). Каталог остаётся после
удаления контейнера. Порт PostgreSQL не публикуется на хост.

Это **не** восстановление бэкапа и не установка legacy-схемы: `.dmp` нужно
восстановить отдельно. Существующий каталог данных можно использовать только
от PostgreSQL 17 и при остановленном другом сервере, работающем с этим каталогом.
Для данных другой major-версии нужен перенос через dump/restore или upgrade.
Изменение пароля/имени БД в env не меняет уже инициализированную БД.

При необходимости `Database__DataDirectory` меняет bind-путь перед подготовкой
Compose, а `Database__UseContainer=false` оставляет только внешнее подключение.
Локальный `aspire run` сохраняет прежнее поведение: контейнер БД включается явно
через `Database__UseContainer=true` и использует named volume. PostgreSQL Keycloak
(`identity-db`) изолирован и по-прежнему хранит данные в своём named volume.

OSRM/Nominatim в Compose включены по умолчанию (локально — по-прежнему opt-in).
Для внешних сервисов задать `Routing:UseContainer=false` / `Geocoding:UseContainer=false`
и соответствующие `BaseUrl`. Порты 5000/8080 доступны API внутри сети Compose,
не публикуются на хост. По умолчанию OSRM читает `./maps/osrm/region.osrm*`,
Nominatim — `./maps/import/region.osm.pbf` и сохраняет индекс в named volume.
Это пути на целевом сервере относительно YAML; наличие данных на машине сборки
не требуется. Копирование YAML не переносит данные карт или volumes.

Параметры публикации: `Routing:DataDirectory`, `Routing:DatasetName` (без `.osrm`),
`Routing:ImageTag` / `Routing:ImageSha256`; `Geocoding:ImportDirectory`,
`Geocoding:PbfFileName`, `Geocoding:ImageTag`, `Geocoding:ExternalVolumeName`.
Для локального запуска Nominatim остаётся `Geocoding:PbfPath` — путь к файлу.
Поддержаны Nominatim 4.4 / PostgreSQL 14 и 5.3 / PostgreSQL 16. Существующий
volume нельзя переносить между этими версиями без отдельной миграции.
`ExternalVolumeName` задаёт точное имя Docker volume с `external: true`, без
автоматического создания пустой базы. Новый пароль для него не генерируется.

## Подтверждённая конфигурация nav.in.ua

Подготовка из корня репозитория:

```powershell
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json
```

Настройки находятся в `deployments/nav.json`, пароли — в `nav.secrets.json` вне Git.
Скрипт задаёт итоговую конфигурацию только для публикации и восстанавливает env
после завершения. Запуск контейнеров не выполняет. Согласовано 07.12.2026:

- origin `https://nav.in.ua`;
- Askoit / Vitex v1 TCP **10485**, Vitex Proto2 TCP **10486**;
- Teltonika и GL200 выключены;
- время GPS в БД **UTC**: пользователь подтвердил `Etc/UTC` на старом сервере,
  старые коллекторы преобразовывали время через `ToLocalTime()`;
- покрытие OSRM/Nominatim — **вся Украина**, существующие данные на сервере;
- OSRM: `./osm/ukraine-latest.osrm*`, образ закреплён по digest
  `sha256:855614a38f464b0558a2ad6eaa7cb8c139f39887da9b38b485ce453c6e6e6124`;
- Nominatim **4.4**, PBF `./osm/ukraine-latest.osm.pbf`, существующий внешний volume
  **`tracknet_nominatim-data`** в `/var/lib/postgresql/14/main`;
- TrackNet PostgreSQL 17 — `./data`, Keycloak — отдельная БД/volume.

Compose нужно разместить рядом с существующей папкой `osm` либо скорректировать
пути. Перед переключением остановить старый Nominatim: два сервера PostgreSQL
не должны одновременно открывать один volume. Старые коллекторы также нужно
остановить до занятия портов 10485/10486. Эта подготовка не останавливает старое ПО.
Локальная выгрузка Киева не входит в комплект для nav.in.ua.

## Проверка и запуск

```powershell
docker compose --env-file ./aspire-output/.env.production -f ./aspire-output/docker-compose.yaml config --quiet
```

После настройки HTTPS, БД и Keycloak запуск на текущем Docker-хосте:

```powershell
docker compose --env-file ./aspire-output/.env.production -f ./aspire-output/docker-compose.yaml up -d
```

`aspire deploy --environment production` объединяет подготовку и запуск.
Для другого сервера нужны также образы: загрузить их в реестр или перенести
через `docker save` / `docker load`, затем указать соответствующие image tags.
Сам `prepare-compose` не публикует образы в удалённый реестр.
В AppHost шаг `prepare-compose` дополнительно зависит от `push`: для текущего
локального registry Aspire этот этап **только присваивает локальные теги**,
которые записаны в `.env`. Без него в 17.0.1 сборка успешна, но Compose ссылается
на ещё не существующие теги. Если позже подключается удалённый registry, эту
зависимость нужно пересмотреть: `push` тогда будет действительно отправлять образы.

Не выполнять `aspire destroy` для обычного обновления: он может удалить volumes.

## Перенос без реестра образов

После успешного `prepare-compose` из корня репозитория:

```powershell
./scripts/Export-ComposeBundle.ps1 -ComposeDirectory ./outputs/compose/nav
```

Скрипт создаёт новый каталог `outputs/production-<дата-время>` с исходным YAML,
секретным `.env.<Name>` (для nav — `.env.nav`), `images.tar.gz`, списком точных тегов, SHA256 и
инструкцией `README.txt`. Образы берутся из разрешённой конфигурации Compose,
включая PostgreSQL. Они должны уже присутствовать локально. Архив сжимается
потоком, без промежуточного несжатого файла. Существующий непустой каталог
назначения не перезаписывается. Скрипт не запускает контейнеры и не копирует БД.

На сервере перенести весь комплект в постоянную папку, затем:

```sh
chmod 600 .env.nav
sha256sum -c images.sha256
docker load -i images.tar.gz
sh ensure-digest-images.sh
docker compose --env-file .env.nav config --quiet
```

До запуска коллекторов восстановить БД/применить SQL-обновления и проверить
`Gps__LegacyTimeZone`: UTC в `SHOW timezone` восстановленного контейнера
не доказывает UTC в старом `position.time` (`timestamp without time zone`).
Старые коллекторы используют `ToLocalTime()`, поэтому требуется зона машины
исходного коллектора. 07.12.2026 тестовая KVK показала `Etc/UTC` без отдельных
настроек роли/БД; часовой пояс исходных данных из этого не определяется.

## Фактическая проверка 07.12.2026

Общий `Prepare-Compose.ps1` проверен на профиле nav и двух отдельных тестовых
установках: разные порты/домены, встроенные и внешние сервисы, изоляция от env
разработчика, отдельные секреты, сохранение секретов при повторном запуске,
спецсимволы в секретах, повторное использование API-образа и отклонение одинаковых
публичных портов. Проверки не запускают контейнеры и не подключаются к БД.

`Prepare-NavCompose.ps1` с подтверждёнными настройками nav.in.ua завершился
успешно: **27/27** шагов, образы API/frontend/identity и двух коллекторов собраны.
Сгенерированы внутренние OSRM/Nominatim, закреплённый digest OSRM и внешний volume
`tracknet_nominatim-data`. Работа с существующей серверной БД Nominatim здесь
не проверялась: ни подключение к серверу, ни запуск его контейнеров не выполнялись.

После исправления повторного использования MSBuild команда `prepare-compose`
для окружения `production` завершилась успешно: 23/23 шага, включая образ API,
frontend и identity. Контейнеры не запускались. Коллекторы в этом окружении
не включены; для их добавления нужны описанные выше флаги до подготовки.

После добавления bind mount повторно выполнены сборка AppHost и `aspire publish`
без явного `Database:UseContainer`. `docker compose config` подтвердил PostgreSQL 17,
подключение API к `postgres`, отсутствие публикации порта БД и разрешение `./data`
относительно каталога YAML. Реальный каталог данных этим прогоном не создавался,
PostgreSQL TrackNet не запускался.

`prepare-compose` завершился успешно (29/29 шагов) в отдельном окружении
`compose-check` с тестовыми OIDC-параметрами, PostgreSQL-ресурсом и всеми четырьмя
коллекторами. Все шесть образов `linux/amd64` присутствуют в Docker по тегам из
итогового `.env`. Проверены Compose config, публикация TCP-портов при закрытых
HTTP-портах коллекторов и `nginx -t` в одноразовом frontend-контейнере.
Рабочие сервисы, база и production-аутентификация не запускались этим прогоном.

Проверка включённого Keycloak выполняется отдельным сценарием:

```powershell
# Сначала подготовить отдельное окружение с тестовым доменом:
$env:Database__UseContainer = 'true'
${env:Parameters__public-origin} = 'https://tracknet.example.invalid'
aspire do prepare-compose --environment identity-check --output-path D:/work-now/tracknet/.local/compose-keycloak/output
cd D:/work-now/tracknet
./scripts/Test-ComposeIdentity.ps1 -OutputDirectory .local/compose-keycloak/output
```

Сценарий создаёт новый Compose project и отдельный volume, запускает только
Keycloak, его БД и тестовый Nginx. Проверяет issuer через proxy, SPA fallback,
callback/logout/PKCE, профиль, создание связанного пользователя служебным клиентом,
отказ в администрировании realm и сохранение пользователя при restart Keycloak.
В `finally` удаляет только свои тестовые контейнеры/volumes. Не использовать
артефакты `identity-check` как готовую production-конфигурацию.
Этот сценарий успешно пройден 07.12.2026, включая проверку прав service account
и сохранение пользователя после перезапуска Keycloak.

С 09.12.2026 API хранит серверные сессии и Data Protection keys в основной PostgreSQL
(`ConnectionStrings:tracknet`), в отдельных таблицах `tracknet_auth_session` и
`tracknet_data_protection_key`. Дополнительный volume для ключей API не требуется.
При первом обновлении со старых inline-cookie потребуется повторный вход; последующие
пересоздания API с той же БД сохраняют сессии. API создаёт таблицы автоматически,
поэтому роли нужны соответствующие права. Бэкапы содержат ключи и требуют защиты.
Подробности и ограничения — [authentication](authentication.md).
