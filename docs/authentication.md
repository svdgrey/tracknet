# Вход и управление пользователями

## Реализованный вход

OAuth 2.0 Authorization Code + PKCE / OpenID Connect. ASP.NET Core проверяет подпись,
issuer, audience, state и nonce. Если провайдер объявляет PAR, параметры авторизации
передаются по серверному каналу. Пароль вводится только на странице Keycloak.
Старый `/api/authenticate`, DummyPasswordEncoder и localStorage JWT не используются.

Keycloak 26.8.2 запускается Aspire в Development на `http://localhost:18080`.
Пароль администратора и секрет confidential-клиента генерируются Aspire и сохраняются
в user-secrets; в Git их нет. Данные Keycloak хранятся в отдельном volume
`tracknet-identity-data` (локальный start-dev/H2, не production-конфигурация).
Приложение открывается по `http://localhost:4200`.

В Docker Compose по умолчанию включён production Keycloak с отдельной PostgreSQL
и volume, по адресу `<public-origin>/identity`. Realm, тема, OIDC-клиент, служебный
клиент управления и профиль импортируются из образа при первом старте. Секреты
генерируются Aspire. Это отдельное хранилище от development H2: пользователи из
него или legacy-БД не переносятся автоматически. Инструкции и проверка:
[docker-compose.md](docker-compose.md).

У .NET — серверная сессия на 8 часов без sliding expiration через штатный `ITicketStore`.
В HttpOnly cookie находится только защищённая ссылка на сессию; claims и токены хранятся
в PostgreSQL. Из токенов провайдера сохраняется только `id_token` для выхода из Keycloak;
Angular его не получает. Неиспользуемые access/refresh-токены удаляются в `OnTicketReceived`.
После перехода со старого формата cookie нужен один повторный вход.
В production cookies Secure и
metadata только HTTPS. На каждом authenticated-запросе проверяется `principal.enabled`,
а актуальная роль и права читаются из PostgreSQL. Для отзыва сессий сверяется digest поля
`principal.password`: после управления записью это случайный маркер, не пароль. Значение
и digest не выдаются в JSON; digest хранится только в шифрованном ticket. Avatar не читается.

Связь — подписанный OIDC claim `tracknet_user_id`, соответствующий постоянному integer id
в `principal`; логин не используется как ключ связи. Этот атрибут Keycloak доступен для
редактирования только администраторам, обычный пользователь не может поменять привязку.
Создание и повторные попытки ищут identity по этому атрибуту; несколько совпадений отклоняются.

Все бизнес-эндпоинты по умолчанию требуют входа. Health endpoints остаются анонимными.
API чтения транспорта проверяют право vehicles.view и [видимость объектов](vehicle-visibility.md);
наличие роли в сессии само по себе не открывает доступ к транспорту.

## Экран входа

`/login` в Angular направляет браузер на OIDC-провайдер. Тема
`identity/themes/tracknet` сохраняет старые HTML-классы, CSS dark-blue, логотип и шрифты.
Геометрия формы сравнивается браузерным тестом со статическим исходным шаблоном Angular 6;
проверены desktop и экран 375 px. Пользователь видит прежнюю форму, размещённую у провайдера.
Кнопка «Увійти як гість» сохранена, но не обходит авторизацию. В данном бэкапе нет
пользователя guest, поэтому гостевой вход завершается ошибкой, как и со старой базой.
Новый пользователь guest автоматически не создаётся.

После входа открывается `/monitoring` в общем авторизованном каркасе. Пустой Home убран;
доступность разделов и действий определяется правами пользователя.

## Подготовка локальных пользователей

После восстановления бэкапа и запуска Aspire:

```powershell
docker ps --format '{{.ID}} {{.Names}} {{.Image}}'
./scripts/Import-DevelopmentUsers.ps1 -DatabaseContainer POSTGRES_ID -IdentityContainer IDENTITY_ID
```

Скрипт работает только с контейнерами, использующими volumes TrackNet. Читает тестовый
бэкап и передаёт старые credentials локальному Keycloak в памяти, без plaintext-файлов
и вывода пользователей/паролей. Keycloak сохраняет пароли своим механизмом хеширования.
Сам импорт PostgreSQL не изменяет. Старые plaintext-пароли не используются .NET для входа.
При сохранении пользователя через новый интерфейс старое поле заменяется случайным маркером
отзыва сессий. Такой пользователь больше не может входить через старую Java-авторизацию.
Повторный запуск пропускает существующие корректно связанные identities; пароль не сбрасывается.
Неправильная существующая привязка или совпадающие без учёта регистра логины требуют разбирательства.
Скрипт — инструмент разработки, не автоматическая процедура миграции production.

Импортированы и проверены 10 identities из тестового бэкапа. Логины/пароли при первом входе
те же, что в бэкапе; после смены пароля в Keycloak источником истины становится Keycloak.
Для production используется отдельный [скрипт переноса legacy-пользователей](legacy-user-import.md)
с dry-run, проверкой конфликтов и сохранением паролей уже связанных identities.
Очистка plaintext-хранения после отключения старого Java-приложения остаётся отдельным этапом.

## API и выход

- GET `/api/auth/login` — начало входа; redirect destination фиксирован, произвольный returnUrl не принимается.
- GET `/api/auth/me` — текущий профиль, роль и права; без credentials или токенов, `Cache-Control: no-store`.
- GET `/api/auth/csrf` — выдача antiforgery cookie/token для текущей сессии.
- POST `/api/auth/logout` — antiforgery validation, удаление cookie и OIDC sign-out у провайдера.
- GET `/api/system` — состояние системы, теперь доступно после входа.

Angular использует top-level POST-форму для выхода: браузер должен пройти перенаправления
провайдера, а не отправлять cross-origin logout через fetch. Callback-пути `/signin-oidc`
и `/signout-callback-oidc` проксируются на API. Без входа API возвращает 401, не HTML.

## Управление пользователями через TrackNet

Реализован `/users`: профили, пароли, группы, права и видимость групп транспорта.
Profile/group/rights/visibility остаются в PostgreSQL, credentials — в Keycloak.
Отдельный серверный клиент `tracknet-management` вызывает Admin API; браузер не получает
admin token/secret. Web OIDC client административных прав не имеет.
Настройка, ограничения и повторные попытки описаны в [управлении пользователями](user-management.md).

## Проверки и конфигурация

```powershell
npm ci
npx playwright install chromium
./scripts/Test-Login.ps1 -DatabaseContainer POSTGRES_ID
./scripts/Test-Database.ps1 -Container POSTGRES_ID -ManagementWrites
```

80 .NET-тестов: чтение БД, видимость и редактирование транспорта, анонимный доступ, просроченная/поддельная/непривязанная сессия,
отзыв сессий, обновление роли, CSRF, Code/PKCE/Secure, отказ провайдера и повторная попытка.
17 браузерных тестов: реальный login/reload/logout, исходная форма и мобильный экран,
невалидный OAuth callback, полный цикл управления временным пользователем и группой, список и редактирование транспорта с ограничениями прав.
Трассы, видео и запись введённых credentials отключены;
скриншоты пустой формы находятся в `.local/screenshots`.

Для внешнего провайдера: `Identity__UseContainer=false` у AppHost; параметры API
`Authentication:Authority`, `ClientId`, `ClientSecret`, `PublicOrigin` задаются через
окружение или user-secrets. Client должен выдавать доверенный tracknet_user_id claim;
callbacks разрешаются только для конкретного PublicOrigin. Для production нужны HTTPS,
production Keycloak/PostgreSQL и управление секретами. Общие Data Protection keys API теперь
хранятся в PostgreSQL вместе с серверными сессиями. Локальный start-dev не предназначен для публикации.

Официальные источники:
[ASP.NET Core OIDC](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-oidc-web-authentication),
[Keycloak realm import](https://www.keycloak.org/server/importExport).

## Серверные сессии (09.12.2026)

`Authentication/ServerSessions.cs` подключает `PostgresTicketStore` через
`CookieAuthenticationOptions.SessionStore`. `SessionDatabase` автоматически создаёт
только две новые таблицы в `ConnectionStrings:tracknet`:

- `public.tracknet_auth_session`: SHA-256 случайного 256-битного идентификатора,
  зашифрованный authentication ticket и срок действия UTC. Сам идентификатор в БД не хранится.
- `public.tracknet_data_protection_key`: XML-ключи Data Protection, общие для экземпляров API
  одной установки (`ApplicationName=TrackNet`). Они сохраняются при пересоздании контейнера.

Cookie содержит защищённый средствами ASP.NET Core идентификатор, а не весь билет.
В интеграционном тесте имя+значение cookie составили 343 байта при claim размером 16 000 символов.
Токены и права в браузер не передаются. Cookie остаётся HttpOnly, SameSite=Lax и Secure
в production. На каждом запросе ticket читается из PostgreSQL, затем выполняется прежняя
проверка пользователя и актуальных прав. Недоступность БД не включает обход авторизации.

Выход удаляет серверную запись. Истёкшие записи сразу перестают приниматься и удаляются
при запуске API и каждый час порциями до 1000. Продление не восстанавливает удалённую
сессию и не увеличивает её исходный срок. Изменение маркера сессии/отключение пользователя
отзывает доступ при следующем запросе. `id_token` остаётся доступен для OIDC logout.

Дополнительный Redis или volume API не нужен. У роли API должны быть права создания
этих таблиц/индекса/sequence и чтения/записи в них. Legacy-таблицы здесь не изменяются.
При переходе на это хранилище старые cookie отвергаются: пользователи входят заново,
а незавершённый вход следует начать с главной страницы. В дальнейшем перезапуск API
с сохранённой БД и теми же настройками авторизации не сбрасывает действующие сессии.
Ключи Data Protection используются также для antiforgery и других защищённых данных API.

Ключи в таблице по умолчанию **не зашифрованы отдельным внешним ключом**. Шифрование
ticket не защищает от обладателя полного дампа, содержащего и ключи. Ограничивать доступ
к БД и бэкапам; не публиковать содержимое этих таблиц. Ключи нельзя очищать вместе с
просроченными сессиями: старые ключи нужны для чтения ещё действующих защищённых данных.

Проверки: `ServerSessionTests` запускаются только с отдельной переменной
`TRACKNET_SESSION_TEST_CONNECTION`, указывающей на одноразовый PostgreSQL с правом
CREATE DATABASE. Каждый тест создаёт свою `tracknet_session_test_<guid>` и удаляет только
её. Проверяются реальный CookieAuthenticationHandler, восстановление после замены API,
OIDC logout с antiforgery, отзыв и replay, истечение срока, очистка, повреждение и
перестановка зашифрованных tickets, отклонение старой inline-cookie. Рабочие БД и бэкапы
для этих тестов не использовать. Unit-тесты авторизации используют отдельный тестовый
in-memory store; в production такого fallback нет.

Проверено 09.12.2026: сборка без предупреждений/ошибок; общий прогон API — 332 passed,
40 skipped (проверки восстановленной legacy-БД не запускались). Все три новых
интеграционных теста сессий прошли на отдельном временном PostgreSQL 17; контейнер
после проверки удалён. На production эти изменения не применялись.

## Nginx: Request Header Or Cookie Too Large (09.12.2026)

На nav.in.ua после длительной сессии повторный вход получал 400; инкогнито работало.
Ответ содержал `Request Header Or Cookie Too Large` от frontend Nginx. Заголовок
включал две части `tracknet-session-…C1/C2` и cookies Keycloak. Это отказ до передачи
запроса API/Keycloak, поэтому пустые логи этих сервисов не исключают ошибку.
Истечение 8-часовой сессии может вызвать новый вход, но само по себе не объясняет 400.
Просроченный PAR `request_uri` в этом случае не был подтверждён причиной.

Исправление: `frontend/nginx/default.conf.template` задаёт
`large_client_header_buffers 4 16k`; `proxy_buffer_size` управляет ответом upstream,
а не входящим Cookie. На внешнем TLS-прокси нужен сопоставимый лимит (в его `http`
или соответствующем `server`), если он отклоняет запрос раньше frontend. В API уменьшен
ticket: сохраняется только нужный для logout `id_token`. PAR, PKCE, nonce, correlation,
CSRF, восьмичасовое ограничение сессии и проверки доступа не отключались.

Временное исправление старого запущенного frontend без пересборки, из папки Compose:

```bash
docker compose exec -T frontend sh -c 'printf "%s\n" "large_client_header_buffers 4 16k;" > /etc/nginx/conf.d/00-tracknet-request-headers.conf && nginx -t && nginx -s reload'
```

Команда меняет только слой текущего контейнера: после его пересоздания файл исчезнет.
Постоянное исправление требует нового frontend-образа; уменьшение новых cookies —
нового API-образа. Это не запускалось на production из локальной среды разработки.
Если cookies уже не помещаются, удалить только cookies nav.in.ua и войти заново;
localStorage с настройками карт удалять не требуется. Не пересылать значения cookies.
Для дальнейшей диагностики достаточно имён, размеров и текста ошибки.

Проверка на отдельном Nginx с синтетическим заголовком: 12 КБ до исправления → 400,
после → 200; 20 КБ по-прежнему → 400. `nginx -t` успешен. Прогон AuthenticationTests:
53 passed, 2 database tests skipped; новый тест проверяет сокращение защищённого
ticket, сохранение `id_token`, идентичности и срока действия. Исправление пока локальное.

Источники: [лимит входящих заголовков Nginx](https://nginx.org/en/docs/http/ngx_http_core_module.html#large_client_header_buffers),
[размер cookie и SaveTokens](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/social/additional-claims).
