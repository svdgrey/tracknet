# TrackNet

Каркас миграции Java / Angular 6 → ASP.NET Core (.NET 11) / Angular 22 с запуском через Aspire 17.
Старая система находится в соседней папке `tracknet.old` и не изменяется.
Рабочие функции старого приложения пока не перенесены: [план миграции](docs/migration.md).

## Требования

- .NET SDK 11 (target framework — .NET 11), runtime ASP.NET Core 11.
- Node.js 22.22.3+, 24.15+ или 26.x, npm.
- Docker нужен только для режима отдельной контейнерной БД; для существующей PostgreSQL не требуется.

## Запуск

Из корня репозитория:

```powershell
dotnet restore TrackNet.slnx
npm --prefix frontend ci
dotnet run --project backend/TrackNet.AppHost
```

Angular: http://localhost:4200. Адрес Dashboard и ссылка входа выводятся в консоль Aspire.
Без строки подключения приложение запускается и показывает «Подключение не настроено».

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
Никакие CREATE/ALTER/INSERT/UPDATE/DELETE и автоматические миграции не выполняются.
Для этой проверки достаточно учётной записи с правом SELECT на `vehicle`.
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

После восстановления откройте http://localhost:4200 — PostgreSQL должен быть доступен.
Проверка через API:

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
- `tests/TrackNet.Api.Tests` — проверки API без БД и при недоступном подключении.

Подробности маппинга, ограничения записи и работа со временем: [доступ к БД](docs/database-access.md).

Эндпоинты: `/alive` — процесс работает; `/health` — доступна таблица транспорта;
`/api/system` — безопасный статус для интерфейса, без паролей и адреса БД.
Проверка таблицы не означает полной проверки всех функций и данных.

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

Скрипт использует пароль внутри окружения процесса, не печатает его и запускает тесты
с `default_transaction_read_only=on`. Без `TRACKNET_TEST_CONNECTION` два теста на реальной
БД явно пропускаются; остальные тесты не требуют PostgreSQL. Данные бэкапа тесты не изменяют.

Перед пересборкой остановите запущенный AppHost (Ctrl+C), чтобы Windows освободила exe-файлы.
Каркас предназначен для локальной разработки; перед развёртыванием рабочих API нужно перенести
авторизацию и ограничения видимости. Production-хостинг Angular пока не настроен.
