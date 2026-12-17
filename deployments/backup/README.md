# Резервное копирование PostgreSQL в Docker

Из каталога deployments/backup на Linux с systemd выполните следующие команды.
Вместо kvk-postgres-1 укажите имя контейнера PostgreSQL конкретной установки.

```bash
sudo install -d -m 700 /var/backups/tracknet
sudo install -m 750 tracknet-backup /usr/local/sbin/
sudo install -m 644 tracknet-backup@.service tracknet-backup@.timer /etc/systemd/system/
sudo systemctl daemon-reload
sudo systemctl start tracknet-backup@kvk-postgres-1.service
sudo systemctl enable --now tracknet-backup@kvk-postgres-1.timer
systemctl list-timers tracknet-backup@kvk-postgres-1.timer
sudo journalctl -u tracknet-backup@kvk-postgres-1.service -n 30
```

Таймер запускает полный pg_dump базы POSTGRES_DB в 02:30 по Киеву.
Имя файла содержит время UTC. Запускайте для одной базы на хосте.
Скрипт проверяет наличие данных таблицы vehicle в оглавлении, читает архив через
pg_restore и создаёт файл SHA-256. Проверка чтения не заменяет пробное восстановление.
Для проверки контрольной суммы запустите sha256sum -c в каталоге с архивом.

После успешного резервирования скрипт удаляет созданные им архивы старше 14 суток
с их контрольными суммами, сохраняя минимум 14 последних архивов.
При свободном месте 10 ГиБ или меньше задание завершается ошибкой.
Дампы остаются на том же сервере. Отдельное хранилище, конфигурацию установки,
роли кластера и картографические данные нужно резервировать отдельно.
