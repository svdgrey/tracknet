# Образы TrackNet в GitHub Container Registry

Workflow `.github/workflows/container-images.yml` запускается при публикации
GitHub Release и вручную через Actions → Run workflow. Обычный push кода или
Git-тега не запускает сборку образов. Сохранение черновика Release тоже не запускает её.
Он проверяет backend, затем публикует семь образов для **Linux amd64**:

- `ghcr.io/svdgrey/tracknet/api`
- `ghcr.io/svdgrey/tracknet/frontend`
- `ghcr.io/svdgrey/tracknet/identity` — Keycloak с темой и realm TrackNet;
- `ghcr.io/svdgrey/tracknet/vitex-proto2`
- `ghcr.io/svdgrey/tracknet/vitex-legacy`
- `ghcr.io/svdgrey/tracknet/teltonika`
- `ghcr.io/svdgrey/tracknet/gl200`

Префикс вычисляется из GitHub repository: перенос репозитория к другому владельцу
меняет адрес новых образов без редактирования workflow. Источник SDK в NuGet.Config
настраивается отдельно. PostgreSQL, OSRM и Nominatim не пересобираются: их версии
остаются в профилях установки.

## Доступ GitHub Actions

Для публикации используется штатный `GITHUB_TOKEN` с `packages: write`.
Пароли установок и серверный доступ workflow не нужны.

Vitex SDK находится в приватном GitHub Packages. Для пакетов SDK, необходимых
TrackNet (включая транзитивные зависимости), в Settings → Manage Actions access
предоставить репозиторию `tracknet` роль Read. Тогда restore использует GITHUB_TOKEN.
Альтернатива — repository secret **VITEX_PACKAGES_TOKEN** с classic PAT,
имеющим `read:packages` и доступ к SDK; если владелец токена отличается от владельца
репозитория, задать repository variable **VITEX_PACKAGES_USERNAME**.
Токен не записывается в образы или артефакты. Локальные NuGet credentials не
переносятся в Actions автоматически.

Backend DB integration tests без отдельной тестовой БД пропускаются по существующим
условиям тестового проекта. Workflow не подключается к production БД.

## Результат сборки

Каждый образ получает теги:

- при ручном запуске без версии и без выбранного Git-тега —
  `<VERSION>-ci.<run-number>.<attempt>`, например `0.1.0-ci.42.1`.
  Базовая версия находится в корневом файле `VERSION`;
- при ручном запуске поле `version` позволяет задать `1.2.3`;
- при публикации Release версия берётся из его тега (`v1.2.3` → `1.2.3`), также для
  ручного перезапуска на этом теге; она имеет приоритет над полем `version`;
- `last` — последняя опубликованная этим workflow сборка;
- служебный уникальный `build-<run-id>-<attempt>` сохраняется для диагностики.

Пример: `ghcr.io/svdgrey/tracknet/api:1.2.3` и
`ghcr.io/svdgrey/tracknet/api:last`. Docker-тег пишется через двоеточие, без точки
перед `last`. Для каждой новой версии использовать новый номер: повторная публикация
с тем же номером заменяет его тег. Повтор старого запуска тоже может переключить `last`.

Теги версии и `last` публикуются только после сборки и проверки полного комплекта
семи образов; сначала все версии, затем все `last`. Workflow сериализованы общей
concurrency group. Реестр не поддерживает атомарное переключение семи тегов:
при сбое в процессе публикации часть `last` может уже измениться. Для согласованного
обновления всех сервисов использовать `images.env`, закреплённый по digest.

После успеха появляется artifact **image-release**:

- `images.env` — только ссылки образов по `sha256` и внутренний порт API;
- `images.json` — commit, build, workflow URL и ссылки образов;
- `images.sha256` — контрольные суммы двух файлов.

При неполной сборке общий релиз не создаётся. Все образы в манифесте должны быть
из одного commit и репозитория; это проверяет `scripts/New-ImageRelease.ps1`.
Artifact хранится 90 дней. При сборке по Release эти же файлы также прикрепляются
к нему как assets. Workflow сам Release не создаёт.
Плавающий тег называется именно `last`; `latest` не создаётся.
По умолчанию генерация Compose продолжает использовать конкретный манифест.

Чтобы выпустить версию, сначала закоммитить и отправить нужные изменения.
На GitHub открыть Releases → Draft a new release, выбрать или создать тег
`v1.2.3` на нужном commit, затем нажать Publish release.
Будет собран именно commit, на который указывает тег. Workflow должен уже
присутствовать в этом commit. Для выпуска файл `VERSION` менять не нужно:
номер берётся из тега Release. Файл служит только резервной базой ручной сборки.

## Обновление четырёх установок

Скачать и распаковать `image-release` из успешного Actions run или скачать
`images.env`, `images.json`, `images.sha256` из assets готового Release.
Сохранить предыдущий комплект YAML/env для отката.
На машине с SDK и Aspire подготовить Compose для каждого профиля:

```powershell
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json `
    -ReuseImagesFrom ./releases/build-123-1/images.env
```

Повторить с профилями остальных клиентов. Реально подтверждён только профиль nav;
прочие создать по `deployments/example.json`, сохранив их собственные параметры.
Образы повторно не собираются. Секреты, домены, порты, БД, карты и набор включённых
коллекторов берутся из конкретного профиля, а не из общего манифеста.

Перенести `outputs/compose/nav/docker-compose.yaml` и `.env.nav` на сервер в
существующий каталог Compose. Данные `./data`, `./osm` и volumes сохраняются.
Для приватных GHCR packages один раз выполнить `docker login ghcr.io -u USERNAME`
и ввести classic PAT с `read:packages` как пароль (не пароль GitHub).
Пользователь токена должен иметь доступ ко всем нужным packages.

```sh
docker compose --env-file .env.nav config --quiet
docker compose --env-file .env.nav pull
docker compose --env-file .env.nav up -d
docker compose --env-file .env.nav ps
```

Для другой установки заменить env-файл. Сначала проверить одну установку, затем
обновить остальные тем же манифестом. Workflow не выполняет автоматический деплой,
миграцию legacy БД или перенос учётных записей. Откат образов — вернуть предыдущие
YAML/env и выполнить `pull`, `up -d`; несовместимые изменения данных требуют
отдельного плана восстановления.

## Проверки скриптов

```powershell
./scripts/Test-ImageRelease.ps1
./scripts/Test-ImageVersion.ps1
./scripts/Test-DeploymentConfiguration.ps1 -ImagesFile ./releases/build-123-1/images.env
```
