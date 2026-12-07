# Образы TrackNet в GitHub Container Registry

Workflow `.github/workflows/container-images.yml` запускается при push в `main`,
публикации GitHub Release и вручную через Actions → Run workflow.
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

Теги имеют вид `build-<run-id>-<attempt>`. После успеха **всех семи** образов
появляется artifact **image-release**:

- `images.env` — только ссылки образов по `sha256` и внутренний порт API;
- `images.json` — commit, build, workflow URL и ссылки образов;
- `images.sha256` — контрольные суммы двух файлов.

При неполной сборке общий релиз не создаётся. Все образы в манифесте должны быть
из одного commit и репозитория; это проверяет `scripts/New-ImageRelease.ps1`.
Artifact хранится 90 дней. Для запуска по событию опубликованного GitHub Release
те же файлы прикрепляются к Release как assets. Workflow сам Release не создаёт.
Нет плавающего `latest`: обновление установок выполняется на конкретный манифест.

## Обновление четырёх установок

Скачать и распаковать `image-release` из успешного Actions run либо скачать файлы
из GitHub Release. Сохранить предыдущий комплект YAML/env для отката.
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
./scripts/Test-DeploymentConfiguration.ps1 -ImagesFile ./releases/build-123-1/images.env
```
