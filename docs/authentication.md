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

У .NET — шифрованная/подписанная HttpOnly cookie-сессия на 8 часов без sliding expiration.
Токены провайдера находятся внутри защищённого authentication ticket и никогда не выдаются
Angular; id_token используется для выхода из Keycloak. В production cookies Secure и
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
production Keycloak/PostgreSQL, управление секретами и постоянные общие Data Protection keys
при нескольких экземплярах API. Локальный start-dev не предназначен для публикации.

Официальные источники:
[ASP.NET Core OIDC](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-oidc-web-authentication),
[Keycloak realm import](https://www.keycloak.org/server/importExport).
