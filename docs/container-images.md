# Образы TrackNet в GitHub Container Registry

Workflow `.github/workflows/container-images.yml` запускается при публикации
GitHub Release и вручную через Actions → Run workflow. Обычный push кода или
Git-тега не запускает сборку образов. Сохранение черновика Release тоже не запускает её.
Он проверяет backend, затем публикует восемь образов для **Linux amd64**:

- `ghcr.io/svdgrey/tracknet/api`
- `ghcr.io/svdgrey/tracknet/frontend`
- `ghcr.io/svdgrey/tracknet/identity` — Keycloak с темой и realm TrackNet;
- `ghcr.io/svdgrey/tracknet/vitex-proto2`
- `ghcr.io/svdgrey/tracknet/vitex-legacy`
- `ghcr.io/svdgrey/tracknet/teltonika`
- `ghcr.io/svdgrey/tracknet/gl200`
- `ghcr.io/svdgrey/tracknet/automate` — отдельный Automate 1.9, включается профилем установки.

SDK `0.1.0-alpha.3` опубликован 09.12.2026; для первого выпуска с Automate runner
должен иметь доступ к новому пакету `Vitex.Automate`, как и к остальным пакетам SDK.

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
восьми образов; сначала все версии, затем все `last`. Workflow сериализованы общей
concurrency group. Реестр не поддерживает атомарное переключение восьми тегов:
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
По умолчанию генерация Compose использует `:last` с `pull_policy: always` для
сервисов TrackNet. Явный `-ReuseImagesFrom images.env` сохраняет фиксацию по digest.

Чтобы выпустить версию, сначала закоммитить и отправить нужные изменения.
На GitHub открыть Releases → Draft a new release, выбрать или создать тег
`v1.2.3` на нужном commit, затем нажать Publish release.
Будет собран именно commit, на который указывает тег. Workflow должен уже
присутствовать в этом commit. Для выпуска файл `VERSION` менять не нужно:
номер берётся из тега Release. Файл служит только резервной базой ручной сборки.

## Обновление четырёх установок

На машине с SDK и Aspire подготовить Compose для каждого профиля. Скачивать
манифест для режима `last` не требуется:

```powershell
./scripts/Prepare-Compose.ps1 -Config ./deployments/nav.json
```

Повторить с профилями остальных клиентов. Реально подтверждён только профиль nav;
прочие создать по `deployments/example.json`, сохранив их собственные параметры.
Образы повторно не собираются. Секреты, домены, порты, БД, карты и набор включённых
коллекторов берутся из конкретного профиля. Для фиксированной версии/отката скачать
`images.env` из одного из пяти сохранённых релизов и указать `-ReuseImagesFrom`.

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
обновить остальные. Workflow не выполняет автоматический деплой,
восстановление legacy БД или перенос учётных записей. Сами API/коллекторы при запуске
применяют [версионированные миграции схемы](database-migrations.md); SQL вручную не нужен.
Сервис с более старым каталогом миграций не запустится на более новой схеме.
Откат совместимых образов — вернуть предыдущие
YAML/env и выполнить `pull`, `up -d`; несовместимые изменения данных требуют
отдельного плана восстановления.

## Автоматическая очистка

После успешной публикации всех образов и файлов релиза job `cleanup` оставляет
до пяти опубликованных GitHub Releases по времени публикации и до пяти версий каждого
из восьми образов. Текущий релиз защищён, в том числе при повторе старой сборки.
Старые Release удаляются вместе с assets; Git-теги и исходный код остаются.
Черновики не являются опубликованными версиями и не удаляются.

Скрипт `scripts/cleanup-container-releases.cjs` сначала читает все страницы API,
строит полный план для всех восьми packages и выводит его в лог, затем удаляет.
`last` и образы сохранённых релизов защищены. При нехватке прав, отсутствии образа
сохранённого релиза или более пяти защищённых версиях очистка завершается ошибкой,
а не удаляет нужные версии. Отдельная ручная версия без Release занимает один из
пяти слотов: тогда сохраняются её `last` и четыре последних Release с их образами.

GitHub Release создаётся до сборки. Если сборка упала до публикации (например, на
NuGet restore), такой Release может не иметь образов. Скрипт не требует его image-тег,
только если тег отсутствует во всех восьми packages и к Release не прикреплены
`images.json`, `images.env` или `images.sha256`. Сам Release учитывается в лимите пяти.
При частичной публикации или пропаже образов Release с манифестом очистка по-прежнему
останавливается до удаления. Ошибка job `cleanup` не отменяет уже опубликованные
образы и тег `last`; новый релиз только ради повторной очистки не нужен.

Для OCI index сохраняются дочерние platform/provenance manifests, даже если они
показаны в GHCR как untagged versions. Поэтому технических записей в Packages
может быть больше пяти, но это не дополнительные версии приложения. Неиспользуемые
старые и orphan manifests удаляются. SDK NuGet-пакеты и сторонние образы не затрагиваются.

Удаление использует `GITHUB_TOKEN`: `contents: write`, `packages: write` и Admin
access репозитория к собственным container packages. Обычно он выдаётся при публикации
из workflow. Если GHCR запретит удаление, проверить Manage Actions access этих восьми
packages; секрет чтения SDK не используется для очистки. Сбой удаления виден как
ошибка job; после частичного удаления повтор безопасен. Старые Actions artifacts
живут по своему сроку (90 дней), локальный Docker-кэш на серверах не очищается.

Функция `run({ github, context, core })` по умолчанию работает в dry-run; workflow
явно передаёт `dryRun: false`. Безопасность плана проверяется тестами с поддельным API.

## Проверки скриптов

```powershell
./scripts/Test-ImageRelease.ps1
./scripts/Test-ImageVersion.ps1
node --test scripts/cleanup-container-releases.test.cjs
./scripts/Test-DeploymentConfiguration.ps1 -ImagesFile ./releases/build-123-1/images.env
```
