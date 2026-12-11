# Вход и управление пользователями

Актуально после перехода на ASP.NET Core Identity (11.12.2026).

Вход выполняет API, без Keycloak и внешнего OIDC-провайдера. Angular `/login`
показывает логин и пароль, получает antiforgery token и отправляет POST `/api/auth/login`.
Пароли и токены не сохраняются в localStorage. Production работает через HTTPS.

`AddIdentityCore<LocalAccount>` использует штатные `UserManager`, `PasswordHasher`,
проверку паролей и lockout. `LocalIdentityStore` — адаптер к одной таблице
`public.tracknet_identity_user` в основной PostgreSQL, через отдельный EF DbContext.
ID совпадает с `principal.id`; таблицы профилей, групп, прав, видимости транспорта
не пересоздаются. `IIdentityUsers` реализует `LocalIdentityUsers`; CRUD пользователей
сохраняет прежние проверки делегирования прав. Регистрации произвольного пользователя нет.
Новые пароли: 12–128 символов, как в редакторе пользователей.

Пять неверных попыток блокируют вход на 15 минут. Счётчик хранится в PostgreSQL;
попытки одного логина сериализуются advisory lock между экземплярами API.
Одновременно выполняются не более двух запросов входа на экземпляр API.
Ответ не раскрывает, существует ли пользователь, отключён он или заблокирован.
Сброс пароля администратором также снимает временную блокировку.

## Сессии и права

Сохранён PostgreSQL `ITicketStore`: `tracknet_auth_session`, зашифрованные tickets,
короткая HttpOnly cookie, срок 8 часов без sliding expiration. Ключи Data Protection
сохраняются в `tracknet_data_protection_key`. Перезапуск контейнера не теряет сессии.
В новых tickets нет access/refresh/id tokens внешнего провайдера.
На каждом запросе проверяются `principal.enabled`, маркер отзыва сессий и актуальные
права из основной БД. Изменение/отключение пользователя отзывает предыдущие сессии.

- GET `/api/auth/login`: совместимый redirect на `/login`.
- GET `/api/auth/csrf`: доступен до входа; выдаёт antiforgery cookie/token, no-store.
- POST `/api/auth/login`: JSON `{username,password}`, обязательный `X-XSRF-TOKEN`.
  Успех — 204; неправильные credentials — 401; CSRF — 400; перегрузка — 429.
- GET `/api/auth/me`: текущий профиль/права, без credentials, no-store.
- POST `/api/auth/logout`: CSRF, удаление серверной сессии, redirect на `/login`.

Health endpoints анонимны, бизнес-эндпоинты по умолчанию требуют входа.
Проверки доступа к объектам остаются в API, роли в cookie их не заменяют.

## Перенос и развёртывание

[Перенос пользователей](identity-migration.md) — обязательный шаг при первом переходе.
Миграция БД №8 создаёт таблицу автоматически, но **не импортирует credentials**.
Импорт — отдельная команда API с предварительной проверкой и явным `--apply`.
Для Keycloak нужны полные offline-export hashes, а не старые пароли из principal.
Поддерживаются Argon2id 1.3, PBKDF2-SHA1/SHA256/SHA512. После успешного входа
UserManager заменяет импортированный хеш штатным хешем ASP.NET Core Identity.
OTP/WebAuthn, внешние identities и обязательные действия не обходятся: импорт
останавливается до явного решения. Это парольный вход TrackNet, не замена SSO-сервера.

Aspire (Development и Compose) больше не запускает `identity`/`identity-db`.
Frontend не проксирует `/identity` и OIDC callbacks. Старые Authentication:Authority,
ClientId/ClientSecret и IdentityManagement настройки не используются.
`identity/` и прежние Keycloak-скрипты сохранены только как исторические материалы
для экспорта/отката, не являются текущей процедурой создания пользователей.

Исходные рекомендации: [ASP.NET Identity custom stores](https://learn.microsoft.com/aspnet/core/security/authentication/identity-custom-storage-providers),
[Keycloak offline export](https://www.keycloak.org/server/importExport).

Оформление /login восстановлено по старому TrackNet: оригинальный logo.png, компактная карточка, поля с подчёркиванием и тёмная кнопка входа. Кнопка гостевого входа удалена по запросу пользователя. Запросы Identity и серверные сессии не изменены.
