# TrackNet

Миграция Java / Angular 6 → ASP.NET Core (.NET 11) / Angular 22 с запуском через Aspire 17.
Старая система находится в соседней папке `tracknet.old` и служит источником legacy-поведения.
Реализованы мониторинг, управление, редакторы карт, отчёты и отдельные GPS-коллекторы;
полная эквивалентность старой системе и production-развёртывание не подразумеваются.

**Для продолжения работы после потери контекста:** [контекст проекта](docs/project-context.md),
[индекс документации](docs/README.md), [текущее поведение UI](docs/current-ui.md).

## Требования

- .NET SDK 11 (target framework — .NET 11), runtime ASP.NET Core 11.
- Node.js 22.22.3+, 24.15+ или 26.x, npm.
- Docker Desktop нужен для локального Keycloak и контейнерной тестовой PostgreSQL.
  При внешних PostgreSQL и OIDC-провайдере можно отключить локальный Keycloak через `Identity__UseContainer=false`.

## Запуск

Из корня репозитория:

```powershell
dotnet restore TrackNet.slnx
npm --prefix frontend ci
dotnet run --project backend/TrackNet.AppHost
```

Angular: http://localhost:4200. Вход перенаправляет на Keycloak со старой формой TrackNet.
Адрес Dashboard и ссылка входа выводятся в консоль Aspire. Без подключения БД health check
покажет ошибку, войти в приложение нельзя: профиль и права читаются из PostgreSQL.
После восстановления базы импортируйте тестовые identities по инструкции ниже.

## Вход и пользователи

```powershell
docker ps --format '{{.ID}} {{.Names}} {{.Image}}'
./scripts/Import-DevelopmentUsers.ps1 -DatabaseContainer POSTGRES_ID -IdentityContainer IDENTITY_ID
./scripts/Configure-DevelopmentManagement.ps1 -IdentityContainer IDENTITY_ID
```

Для первоначальной тестовой копии импортировались 10 пользователей с исходными логинами и паролями.
Это исторический результат, а не состав любой подключённой БД.
Повторный импорт не сбрасывает credentials. Вход через Code + PKCE, сессия в HttpOnly cookie,
выход завершает также сеанс Keycloak. [Подробности авторизации и проверки](docs/authentication.md).
Раздел `/users` управляет пользователями, паролями, группами, правами и видимостью групп транспорта
в интерфейсе TrackNet со старыми стилями. Сервер обращается к Keycloak через отдельную сервисную
учётную запись; секреты не попадают в браузер. См. [управление пользователями](docs/user-management.md).

Раздел `/vehicles` показывает транспорт и группы в прежних стилях. Проверка видимости
выполняется в API для списка и запросов по ID. Есть поиск, сортировка и фильтр группы.
Доступны [создание, редактирование и удаление транспорта и групп, фотографии](docs/vehicle-editing.md) с проверкой прав,
CSRF и защитой от конфликтов сохранения. См. [правила видимости](docs/vehicle-visibility.md).

Раздел `/modules`: [управление GPS-модулями](docs/gps-modules.md), назначение транспорту и проверка прав.

Раздел `/monitoring`: [карта последних позиций](docs/monitoring.md), группы, поиск, слой геозон и проверка видимости.

В мониторинге доступна [история поездок за день и период](docs/trip-history.md): трек, пробег и список поездок.
Также доступна [история въезда и выезда из геозон](docs/geozone-history.md) за день и период с проверкой видимости транспорта.
Основной вход в отчёты — `/reports`: очередь заданий и мастер `/reports/new`.
Файлы формируются по [старым шаблонам и алгоритмам](docs/legacy-reports.md);
подробности очереди — [report-jobs](docs/report-jobs.md). Ниже также перечислены специализированные представления.

Раздел `/reports/geozones`: [отчёты по геозонам](docs/geozone-reports.md), печать и оформленный Excel через ClosedXML.
Раздел `/reports/trips`: [отчёты по поездкам и стоянкам](docs/trip-reports.md) за день и период, печать и Excel через ClosedXML.
Раздел `/reports/geozone-stops`: [стоянки в геозонах](docs/geozone-stop-reports.md), итоги по зонам, печать и Excel через ClosedXML.
Раздел `/reports/module-state`: [состояние GPS-модулей на выбранный момент](docs/module-state-reports.md), печать и Excel через ClosedXML.

Раздел `/geozones`: [управление геозонами](docs/geozones.md), рисование и редактирование границ на карте,
создание, сохранение и удаление с проверкой прав и защитой от конфликтов.

Раздел `/saved-routes`: [управление сохранёнными маршрутами](docs/saved-routes.md),
редактирование порядка и координат точек с проверкой прав. Подключён [OSRM](docs/osrm.md): путь по дорогам, расстояние, время и инструкции движения. [Nominatim](docs/nominatim.md) ищет адреса и добавляет выбранные точки в маршрут.

## Подключение к старой базе

Сохраните строку подключения в user-secrets AppHost, заменив значения на свои:

```powershell
dotnet user-secrets set "ConnectionStrings:tracknet" "Host=DB_HOST;Port=5432;Database=tracknet;Username=DB_USER;Password=DB_PASSWORD" --project backend/TrackNet.AppHost
dotnet run --project backend/TrackNet.AppHost
```

Aspire передаёт подключение API. Для запуска без Aspire задайте тот же секрет в проекте
`backend/TrackNet.Api` либо переменную окружения `ConnectionStrings__tracknet`.
Не записывайте рабочий пароль в отслеживаемые файлы репозитория.

Npgsql проверяет чтение колонок `public.vehicle`, в том числе унаследованных от `mobile`.
Health check выполняет только чтение; EF-миграции legacy-схемы не выполняются.
Дополнительные функции требуют SQL из `scripts/sql`; очередь отчётов создаёт собственные таблицы
идемпотентно через `ReportJobStore`. Проверяйте требования конкретной функции.
Для health check достаточно SELECT на `vehicle`. Управление пользователями требует прав записи
на `principal`, `user_group`, таблицы видимости и использования соответствующих sequences.
Управление транспортом требует INSERT/UPDATE/DELETE на `vehicle`/`vehicle_group`/`images`, права на sequences и INSERT/DELETE на
`vehicle_group_link`/`vehicle_visibility`/`vehicle_group_visibility`, а также SELECT на модули и справочники.
Подключение проверено на копии старой БД, восстановленной из `db-backup/tracknet-2024-06-24.dmp`
в отдельный PostgreSQL 17 контейнер Aspire. Рабочий сервер не изменялся.

**Не запускайте архивный `tracknet.sql` поверх существующей БД:** скрипт содержит DROP DATABASE.

## Отдельная БД для разработки

```powershell
$env:Database__UseContainer = 'true'
dotnet run --project backend/TrackNet.AppHost
```

Docker Desktop должен быть запущен. Aspire использует PostgreSQL 17 с постоянным volume;
при повторном запуске восстановленные данные сохраняются. Чтобы вернуться к внешней БД,
удалите переменную: `Remove-Item Env:Database__UseContainer`.

При первом запуске база пустая. В другом терминале найдите контейнер PostgreSQL 17,
созданный этим AppHost, и передайте его ID в скрипт:

```powershell
docker ps --filter ancestor=postgres:17 --format '{{.ID}} {{.Names}}'
./scripts/Restore-TestDatabase.ps1 -Container CONTAINER_ID
```

Скрипт проверяет принадлежность volume проекту TrackNet и отсутствие объектов в public,
затем восстанавливает дамп одной транзакцией. Повторное восстановление в непустую базу
отклоняется. Старые владельцы и ACL не переносятся; все восстановленные объекты принадлежат
пользователю контейнера. Повторное создание public исключается, остальные объекты сохраняются.
Пароль берётся из окружения внутри контейнера и не выводится. Дамп не попадает в Git.

После восстановления импортируйте identities, откройте http://localhost:4200 и войдите —
PostgreSQL должен быть доступен. Анонимная проверка готовности выполняется по `/health`
API (порт API смотрите в Aspire). `/api/system` требует authenticated-сессию.
Проверка анонимного доступа (ожидается 401):

```powershell
Invoke-RestMethod http://localhost:4200/api/system
```

Проверенный результат для этого дампа: 44 автомобиля, 56 модулей, 2 геозоны,
11 644 142 позиции; `database: ready`. Это проверка восстановления и чтения схемы,
а не проверка ещё не перенесённой бизнес-логики. Исходный сервер PostgreSQL не затрагивается.

## Раздельный запуск

```powershell
dotnet run --project backend/TrackNet.Api
# В другом терминале:
npm --prefix frontend start
```

API слушает http://localhost:5173. Angular проксирует `/api` на этот адрес;
при запуске через Aspire адрес передаётся в `API_URL`. Строка подключения в браузер не передаётся.

## Структура

- `backend/TrackNet.AppHost` — оркестрация процессов, внешняя или контейнерная БД.
- `backend/TrackNet.Api` — API, пул подключений Npgsql и проверка старой схемы.
- `backend/TrackNet.Data` — EF Core 11: модель существующей БД; Npgsql: ограниченные выборки истории GPS.
- `backend/TrackNet.ServiceDefaults` — health checks, OpenTelemetry: логи, метрики, трассировка.
- `frontend` — новый Angular standalone-проект с HttpClient и экраном состояния.
- `identity` — конфигурация локального OIDC realm и оригинальная тема экрана входа.
- `tests/TrackNet.Api.Tests` — проверки API без БД и при недоступном подключении.

Подробности маппинга, ограничения записи и работа со временем: [доступ к БД](docs/database-access.md).

Эндпоинты: `/alive` — процесс работает; `/health` — доступна таблица транспорта;
`/api/system` — статус для авторизованного пользователя, без паролей и адреса БД.
Проверка таблицы не означает полной проверки всех функций и данных.

Управление значениями справочников транспорта: [описание и права](docs/catalogs.md).

Все семь активных видов старых отчётов доступны с печатью и Excel через ClosedXML:
[соответствие старым отчётам и особенности расчётов](docs/report-coverage.md).

Новый отдельный приёмник [Vitex Proto2 в Aspire](docs/vitex-collector.md) сохраняет GPS через общую библиотеку `TrackNet.Gps`.
Отдельный [приёмник Teltonika Codec 8/8E](docs/teltonika-collector.md) использует ту же библиотеку записи GPS и сохраняет исходные IO; для него требуется явное применение `scripts/sql/001-gps-io.sql`.
В карточке мониторинга доступны [датчики Teltonika](docs/teltonika-sensors.md): базовые единицы FMB, время показаний и проверка видимости транспорта.
Для редакторов транспорта доступна [калибровка топлива в литры](docs/fuel-calibration.md); требуется дополнительная схема `scripts/sql/002-fuel-calibration.sql`.
В мониторинге доступен [график уровня топлива за день и период](docs/fuel-history.md) по текущей калибровке, с проверкой видимости транспорта.

## Проверки

```powershell
dotnet build TrackNet.slnx
dotnet test TrackNet.slnx
npm --prefix frontend run build
npm --prefix frontend run typecheck
```

Для проверки EF и истории GPS на восстановленном бэкапе после сборки запустите Aspire
в контейнерном режиме, затем в другом терминале:

```powershell
docker ps --filter ancestor=postgres:17 --format '{{.ID}} {{.Names}}'
./scripts/Test-Database.ps1 -Container CONTAINER_ID
```

Скрипт использует пароль внутри окружения процесса и не печатает его. Без
`TRACKNET_TEST_CONNECTION` DB-тесты пропускаются; изменяющие проверки требуют дополнительно
`TRACKNET_TEST_WRITES=1` (`-ManagementWrites` у скрипта). Такие проверки запускайте только на
изолированной тестовой копии. Скрипт рассчитан на Aspire-контейнер и БД `tracknet`.

Перед пересборкой остановите запущенный AppHost (Ctrl+C), чтобы Windows освободила exe-файлы.
Права и видимость проверяются в API реализованных разделов. Полное production-развёртывание
не подтверждается локальными тестами; отдельно проверяйте хостинг, конфигурацию и доступность коллекторов.

### Текущий статус связи модулей

«На зв’язку» в списке модулей и мониторинге определяется активными авторизованными TCP-сессиями Teltonika/Vitex Proto2/Vitex Legacy в памяти коллектора. `module.state` из старой БД для текущего состояния не используется. Новый процесс начинает с пустого списка; закрытие/таймаут сессии снимает статус. Отвязанный от транспорта модуль также может быть подключён. История GPS и время последнего сообщения сохраняются независимо от этого статуса.

Aspire передаёт API `Connections:Collectors` (HTTP-адреса включённых коллекторов) и общий случайный `Connections:Key`. Для применения этой конфигурации после обновления нужен перезапуск AppHost. При отдельном развёртывании задайте API массив `Connections:Collectors` и одинаковый секрет `Connections:Key` у API и коллекторов через защищённую конфигурацию. Служебный `GET /internal/connections` требует заголовок `X-Collector-Key`; его не следует публиковать наружу, между хостами используйте защищённую сеть/HTTPS. При недоступности коллектора API не использует старый положительный статус. Без настроенных коллекторов все модули отображаются офлайн.

Старый протокол Vitex/AskoIT перенесён в [отдельный коллектор](docs/vitex-legacy-collector.md): GPS v2/v3/v4, TCP 5029, `Collectors:VitexLegacy:Enabled`.

Источники тайлов настраиваются на backend: [Map:Sources и общая панель карт](docs/map-sources.md). Основная карта помечается `Main: true`, остальные подключаются прозрачными слоями.

[Queclink GL200](docs/gl200-collector.md) — отдельный коллектор TCP 5030,
`Collectors:Gl200:Enabled`, авторегистрация по IMEI, GPS/архив, heartbeat и паспорт GTVER.
Vitex Legacy/AskoIT — первый протокол Vitex (Vitex v1), не отдельный производитель.

[Vitex Automate 1.9](docs/automate-collector.md) — отдельный коллектор контроллеров,
TCP 5031, `Collectors:Automate:Enabled`. Регистрация по паспорту SDK, STATUS в JSONB,
исходящая очередь PostgreSQL; управление выходами разрешается отдельно для моделей.
Обязательна `Collectors:Automate:DeviceTimeZone`; по умолчанию сервис выключен.
Используются опубликованные NuGet Messages/Automate alpha.3; для восстановления нужен доступ к приватному реестру SDK.
