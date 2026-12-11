# Перенос пользователей на ASP.NET Core Identity

Сначала сохраните дампы основной БД и Keycloak, прежний Compose и точные версии
образов. Не удаляйте identity volume. Команды ниже выполняются в `/opt/tracknet`.
Перенос предполагает остановку изменения пользователей до завершения проверки.
Позиции, транспорт, группы и права не удаляются и не перенумеровываются.

## nav.in.ua: экспорт существующего Keycloak

Используйте **старый Compose**, пока в нём ещё есть `identity` и `identity-db`.
Admin Console partial export не содержит необходимых password hashes.
Полный export содержит чувствительные credentials — не публикуйте и не присылайте его в чат.

```bash
cd /opt/tracknet
umask 077
mkdir -p migration
# Все экземпляры Keycloak должны быть остановлены; его PostgreSQL остаётся запущенным.
docker compose stop identity
docker compose up -d identity-db
docker compose run --no-deps --name tracknet-identity-export identity \
  export --optimized --realm tracknet --users realm_file --dir /tmp/tracknet-export
```

После успешного завершения:

```bash
docker cp tracknet-identity-export:/tmp/tracknet-export/tracknet-realm.json migration/tracknet-realm.json
chmod 600 migration/tracknet-realm.json
docker rm tracknet-identity-export
```

Удаляется только временный контейнер экспорта. Данные Keycloak остаются в его БД.
При ошибке экспорта не переходите к переключению; для возврата входа:
`docker compose up -d identity`.

## Импорт в новую API

Загрузите образ релиза с ASP.NET Core Identity. Используйте новый Compose без
`identity`/`identity-db` и зависимостей от них. Сохраните прежнее имя Compose-проекта,
основную БД, bind mounts, ключи и настройки коллекторов. `postgres` должен работать.
Можно использовать и прежний Compose для команды ниже: `--no-deps` не запустит Keycloak.

Предварительная проверка (пользователи не изменяются; аддитивные миграции схемы применяются):

```bash
docker compose run --rm --no-deps -T --entrypoint dotnet api \
  /app/TrackNet.Api.dll --import-keycloak - < migration/tracknet-realm.json
```

Результат: JSON со счётчиками `Created`, `AlreadyImported`, `Disabled`, `Applied:false`.
Если проверка успешна, применить тот же файл:

```bash
docker compose run --rm --no-deps -T --entrypoint dotnet api \
  /app/TrackNet.Api.dll --import-keycloak - --apply < migration/tracknet-realm.json
```

Все пользователи переносятся одной транзакцией. Импорт сверяет `tracknet_user_id`,
логины и уникальность, требует покрытия всех активных профилей. Отсутствующие связи,
дубли, неподдерживаемые credentials/OTP, временные пароли и required actions останавливают
перенос целиком. Отключённые пользователи не активируются. Права читаются из прежних
таблиц TrackNet, а не из realm roles. Импорт не создаёт пользователей без прежнего профиля.

Повторный запуск пропускает уже импортированные совпадающие записи и **не возвращает
старый пароль**. Конфликт другого источника/ID останавливает перенос. Старое поле
`principal.password` заменяется случайным маркером отзыва сессий при первом импорте;
plaintext-пароль больше не остаётся способом входа. Понадобится повторный вход пользователей.

Обновите все включённые сервисы одного релиза: коллекторы тоже используют общий
каталог миграций и должны знать версию БД №8. После успешного импорта:

```bash
docker compose up -d
```

Проверьте вход администратора и обычного пользователя, права/видимость транспорта,
редактирование пользователя, выход и повторный вход. Затем остановите старые
`identity` и `identity-db`, если они ещё работают. Если удалили их из нового Compose,
используйте сохранённый старый файл или известные имена контейнеров для остановки.
**Не используйте `down -v` и не удаляйте их volumes для освобождения RAM:** достаточно stop.
Экспорт храните как защищённый бэкап вне web root и репозитория.

## Старая база Киевводоканала без Keycloak

Только если эта установка действительно ещё использует старые plaintext credentials,
а не изменённые пароли Keycloak:

```bash
docker compose run --rm --no-deps -T --entrypoint dotnet api /app/TrackNet.Api.dll --import-legacy-users
docker compose run --rm --no-deps -T --entrypoint dotnet api /app/TrackNet.Api.dll --import-legacy-users --apply
```

Импорт хеширует пароли, сохраняет ID и disabled-state. Старый пароль заменяется маркером
в той же транзакции. Если обнаружен `!oidc:`/другой маркер либо пустой пароль — импорт
останавливается; для такой базы нужен экспорт Keycloak. Смешивать два источника не следует.
Уже импортированные записи пропускаются. API никогда не использует plaintext fallback.

Для локальной разработки те же команды доступны через `dotnet run --project
backend/TrackNet.Api -- --import-keycloak <путь> [--apply]` или `--import-legacy-users`.
Подключение задаётся через `ConnectionStrings__tracknet`/user-secrets, не аргументом с паролем.

## Откат

Не удаляйте новый credential table или журнал миграций. Старая версия приложения,
которая знает только миграции 1–7, откажется работать с версией 8. Для полного отката
нужны согласованные бэкапы обеих БД и прежние образы; не откатывайте основную БД поверх
новых GPS-позиций без отдельного плана сохранения этих данных. Пароли, изменённые после
перехода, не синхронизируются обратно в Keycloak. До завершения проверки храните старую
БД Keycloak, экспорт и прежние артефакты развёртывания.
