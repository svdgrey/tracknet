# Документация TrackNet

Англоязычные тексты для Scalar находятся в [docs/api](api/). [Overview.md](api/Overview.md) содержит введение.
В файлах разделов заголовок `## GET /api/vehicles` задаёт метод и путь, первый абзац — название операции, остальные — описание.
После правок пересоберите TrackNet.Api. Документация `/api/docs` доступна без входа. Scalar использует `/api/openapi/scalar.json` и отправляет тестовые запросы только с `X-API-Key`. Полная схема `/api/openapi/v1.json` также описывает сессии фронтенда.

Авторизация с 11.12.2026: [ASP.NET Core Identity](authentication.md), [перенос пользователей](identity-migration.md).

Для восстановления контекста сначала прочитать [project-context](project-context.md).
Раздел коллекторов и SDK актуализирован 09.12.2026; общий обзор сверялся 04.12.2026.
Детальные документы создавались на разных этапах: пометки о
ранних экранах/аудитах отделяют исторические записи от текущего поведения.

Текущие договорённости по интерфейсу — [current-ui](current-ui.md),
по итоговым Excel-файлам — [legacy-reports](legacy-reports.md).
Числа тестов в старых документах описывают прошлые прогоны, не текущую проверку.

## Начать здесь

- [Контекст проекта для следующей сессии](project-context.md)
- [Автоматические миграции БД и журнал версий](database-migrations.md)
- [Сборка контейнеров и Docker Compose](docker-compose.md)
- [GitHub Actions: образы в GHCR и обновления установок](container-images.md)
- [Настройки нескольких установок и обновления](../deployments/README.md)
- [Текущий интерфейс карт и управления](current-ui.md)
- [План переноса TrackNet](migration.md)
- [Сверка старого интерфейса — 2026-11-28](legacy-ui-audit.md)
- [Сверка списка и редактора транспорта](vehicle-ui-audit.md)

## Доступ и управление

- [Вход и управление пользователями](authentication.md)
- [Перенос пользователей Киевводоканала из старой базы без Keycloak](identity-migration.md#старая-база-киевводоканала-без-keycloak)
- [Историческая инструкция: перенос legacy-пользователей в Keycloak](legacy-user-import.md)
- [Управление пользователями](user-management.md)
- [Список транспорта и видимость](vehicle-visibility.md)
- [Редактирование транспорта и групп](vehicle-editing.md)
- [Управление GPS-модулями](gps-modules.md)
- [Живой трейс устройств и экспорт JSON](device-trace.md)
- [Справочники транспорта](catalogs.md)
- [Доступ к существующей PostgreSQL](database-access.md)

## Мониторинг и карты

- [Мониторинг: последние позиции](monitoring.md)
- [Monitoring shell comparison](monitoring-shell.md)
- [Дерево транспорта](transport-tree.md)
- [Shared toolbar tag search](tag-search.md)
- [Окно транспорта на карте](vehicle-window.md)
- [«Спостерігати»](map-follow.md)
- [Правая панель истории поездок](history-panel.md)
- [История поездок](trip-history.md)
- [История въезда и выезда из геозон](geozone-history.md)
- [Поиск адреса на карте](map-address-search.md)
- [Печать карты](map-print.md)
- [Источники тайлов карты](map-sources.md)
- [Управление геозонами](geozones.md)
- [Сохранённые маршруты](saved-routes.md)
- [Расчёт маршрутов через OSRM](osrm.md)
- [Поиск адресов через Nominatim](nominatim.md)

## Отчёты

- [Совместимость отчётов со старым TrackNet](legacy-reports.md)
- [Persistent report jobs](report-jobs.md)
- [Перенесённые отчёты](report-coverage.md)
- [Отчёты по поездкам и стоянкам](trip-reports.md)
- [Отчёты по контрольным зонам](geozone-reports.md)
- [Отчёты по стоянкам в геозонах](geozone-stop-reports.md)
- [Отчёт по состоянию GPS-модулей](module-state-reports.md)

## Приём и датчики

- [Недостоверный GPS, сохранение датчиков и область в .env](gps-quality.md)
- [Сверка первого протокола трекера с документом v2.0](vitex-track-v2.0-audit.md)
- [Первый протокол трекера v2.0 — исходный PDF](vitex-track-protocol-v2.0.pdf)

- [External Vitex Device SDK and shared message contracts](device-sdk.md)
- [Общий менеджер сообщений, PostgreSQL inbox/outbox и границы протоколов](device-messaging.md)
- [Queclink GL200](gl200-collector.md)
- [Teltonika: отдельный приёмник в Aspire](teltonika-collector.md)
- [Приём GPS через Vitex Proto2](vitex-collector.md)
- [Старый Vitex (AskoIT)](vitex-legacy-collector.md)
- [Automate v1.9: полная Markdown-копия финального протокола](vitex-automate-protocol-v1.9.md)
- [Automate v1.9: сверка финальной спецификации, отдельная библиотека SDK и границы реализации](automate-v1.9-review.md)
- [Датчики Teltonika в мониторинге](teltonika-sensors.md)
- [Калибровка топлива](fuel-calibration.md)
- [График уровня топлива](fuel-history.md)
- [Предполагаемые заправки и сливы](fuel-events.md)

## UI-библиотека

- [Optimus UI frontend](optimus-migration.md)

## Практические источники

- [Корневой README](../README.md): запуск и конфигурация.
- `backend/TrackNet.AppHost/Program.cs`: фактическая оркестрация, порты и переменные.
- `scripts/sql`: GPS IO, калибровка топлива, очередь отчётов, поля модуля и очистка старых позиций.
- `tests/TrackNet.Api.Tests/Fixtures/README.md`: воспроизведение Java-эталона отчётов.
- `../libraries/vitex-device-sdk/docs`: документация общего SDK в отдельном репозитории; см. [подключение](device-sdk.md).

При изменениях обновлять профильный документ; при изменении архитектуры, ограничений
или пользовательских договорённостей — также `project-context.md`. Не записывать секреты
и не объявлять непроверенный production-сценарий работающим.
