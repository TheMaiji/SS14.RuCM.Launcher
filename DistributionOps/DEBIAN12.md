# RuCM Phase V на Debian 12

Выполнять только после отдельного разрешения на развёртывание. Пример ниже
предполагает один origin, существующий каталог
`/var/www/rucm-distribution/engine` и работающий TLS для `cdn.rumc.dev`.
Конфигурация использует отдельное утверждение Stable по SHA‑256 подписанного
манифеста. Подготовьте проверенный checkout лаунчера и действующие **публичные**
PEM в каталоге установки.

## 1. Пакеты, учётные записи и каталоги

В административном сеансе Debian 12:

```sh
sudo apt-get update
sudo apt-get install --yes ca-certificates curl openssh-server python3 rsync
tmpdeb=$(mktemp -d)
curl --fail --silent --show-error --proto '=https'   https://packages.microsoft.com/config/debian/12/packages-microsoft-prod.deb   -o "$tmpdeb/packages-microsoft-prod.deb"
sudo dpkg -i "$tmpdeb/packages-microsoft-prod.deb"
rm "$tmpdeb/packages-microsoft-prod.deb"
rmdir "$tmpdeb"
sudo apt-get update
sudo apt-get install --yes dotnet-runtime-10.0
dotnet --list-runtimes

sudo adduser --system --group --no-create-home --home /nonexistent   --shell /bin/sh rucm-deploy
sudo install -d -o root -g root -m 0755 /opt/rucm-release/ops /opt/rucm-release/tool /etc/rucm-release
sudo install -d -o root -g root -m 0755 /etc/ssh/rucm-authorized
sudo install -d -o root -g root -m 0755 /var/lib/rucm-release
sudo install -d -o rucm-deploy -g rucm-deploy -m 0700 /var/lib/rucm-release/history
sudo install -d -o root -g rucm-deploy -m 0750 /var/lib/rucm-release/stable-approvals

ENGINE=/var/www/rucm-distribution/engine
sudo test -f "$ENGINE/stable/manifest.json"
sudo test -f "$ENGINE/experimental/manifest.json"
sudo test -d "$ENGINE/packages"
sudo namei -l "$ENGINE/stable/manifest.json"
sudo stat -c '%n %U:%G %a' "$ENGINE" "$ENGINE/packages" "$ENGINE/stable" "$ENGINE/experimental"
```

Сделайте резервную копию по разделу 6 перед изменением прав. Проверьте, что
проверяемые пути не являются ссылками, и сверяйте вывод при наличии ACL или
нестандартного владельца. Для обычного origin с Nginx, который читает
публичные файлы, используйте:

```sh
sudo chown root:root "$ENGINE"
sudo chmod 0755 "$ENGINE"
sudo chown rucm-deploy:rucm-deploy "$ENGINE/packages" "$ENGINE/stable" "$ENGINE/experimental"
sudo chmod 0755 "$ENGINE/packages" "$ENGINE/stable" "$ENGINE/experimental"
sudo touch "$ENGINE/.publish.lock"
sudo chown rucm-deploy:rucm-deploy "$ENGINE/.publish.lock"
sudo chmod 0600 "$ENGINE/.publish.lock"
sudo -u rucm-deploy test ! -w "$ENGINE"
sudo -u rucm-deploy test ! -w /etc/rucm-release
sudo -u rucm-deploy test ! -w /var/lib/rucm-release/stable-approvals
sudo -u rucm-deploy test -w "$ENGINE/packages"
sudo -u rucm-deploy test -w "$ENGINE/stable"
sudo -u rucm-deploy test -w "$ENGINE/experimental"
```

Существующие ZIP должны читаться веб-сервером. Отдавайте манифесты без
устаревающего кэша, а ZIP по SHA‑256 — с immutable cache. Отключите
отрицательное кэширование путей новых ZIP. Закройте доступ к временным
файлам, листингу и файлу блокировки. Сохраните действующую конфигурацию
`/fork/rumc/`.

## 2. Установка программ и публичных ключей

На доверенной сборочной машине соберите только CLI для архитектуры Debian.
Для amd64:

```sh
dotnet publish RuCm.ManifestTool/RuCm.ManifestTool.csproj   -c Release -r linux-x64 --self-contained false -o ./manifest-tool-linux-x64
```

На Debian, из проверенного checkout и с этим каталогом рядом:

```sh
sudo rsync -rt --chown=root:root --chmod=D755,F644   manifest-tool-linux-x64/ /opt/rucm-release/tool/
sudo install -o root -g root -m 0644 DistributionOps/release.py   DistributionOps/receive.py DistributionOps/notify.py /opt/rucm-release/ops/
sudo install -o root -g root -m 0644 archive-public.pem manifest-public.pem /etc/rucm-release/
sudo /usr/bin/dotnet /opt/rucm-release/tool/RuCm.ManifestTool.dll inspect stable   /var/www/rucm-distribution/engine/stable/manifest.json /etc/rucm-release/manifest-public.pem
```

Сверьте оба публичных ключа с выпущенным лаунчером по доверенному каналу.
Оставьте закрытые ключи подписи на рабочей станции владельца.

## 3. SSH и утверждение Stable

Установите **публичный SSH-ключ транспорта**. Для администратора это
проверенный файл `deployment-transport.pub`. Команда ниже сохраняет
ограничение `restrict` независимо от владельца учётной записи приложения.

```sh
{ printf 'restrict '; cat deployment-transport.pub; }   | sudo tee /etc/ssh/rucm-authorized/rucm-deploy >/dev/null
sudo chmod 0644 /etc/ssh/rucm-authorized/rucm-deploy

sudo tee /etc/ssh/sshd_config.d/70-rucm-release.conf >/dev/null <<'EOF'
Match User rucm-deploy
    AuthorizedKeysFile /etc/ssh/rucm-authorized/%u
    AuthenticationMethods publickey
    PasswordAuthentication no
    KbdInteractiveAuthentication no
    PermitTTY no
    PermitUserRC no
    DisableForwarding yes
    ForceCommand /usr/bin/timeout --kill-after=5s 210s /usr/bin/python3 -B /opt/rucm-release/ops/receive.py --tool /opt/rucm-release/tool/RuCm.ManifestTool.dll --root /var/www/rucm-distribution/engine --history /var/lib/rucm-release/history --archive-public /etc/rucm-release/archive-public.pem --manifest-public /etc/rucm-release/manifest-public.pem --stable-approvals /var/lib/rucm-release/stable-approvals
Match all
EOF
sudo /usr/sbin/sshd -t
sudo /usr/sbin/sshd -T -C user=rucm-deploy,host=localhost,addr=127.0.0.1   | grep -E 'forcecommand|disableforwarding|authorizedkeysfile|authenticationmethods|permittty'
sudo systemctl reload ssh
```

Владелец проверяет предложенный Stable и утверждает точный SHA‑256 манифеста.
Администратор фиксирует это утверждение отдельной командой. Обычная отправка
через `rucm-deploy` выполняется без root и sudo.

```sh
printf 'Утверждённый SHA-256 манифеста Stable: '
read -r SHA
printf '%s\n' "$SHA" | grep -Eq '^[a-f0-9]{64}$' &&
  sudo install -o root -g rucm-deploy -m 0640 /dev/null     "/var/lib/rucm-release/stable-approvals/$SHA.approved"
```

В локальном инструменте отправьте тот же SHA в `publish stable --approve`.
Старый маркер утверждения не даёт повторно опубликовать старый sequence.
Отзыв ещё не использованного утверждения возможен удалением соответствующего
файла администратором до начала передачи.

## 4. Мониторинг и доставка

Подготовьте HTTPS-приёмник JSON с заголовком `Idempotency-Key`. Приёмник
должен атомарно отклонять повтор ключа после принятия события. Это сохраняет
дедупликацию и при потере HTTP-ответа. Записи вида `ok → ошибка → ok`
дают одно предупреждение и одно уведомление о восстановлении. Порог
истечения повышается через 72, 48 и 24 часа. Отдельный отказ доставки
виден как отказ oneshot-сервиса.

```sh
sudo install -o root -g root -m 0644 DistributionOps/rucm-monitor.service   DistributionOps/rucm-monitor.timer /etc/systemd/system/
sudo install -o root -g root -m 0600 /dev/null /etc/rucm-release/monitor.env
sudo install -o root -g root -m 0600 /dev/null /etc/rucm-release/webhook-token
sudoedit /etc/rucm-release/monitor.env
sudoedit /etc/rucm-release/webhook-token
```

В `monitor.env` задайте `RUCM_ALERT_URL=https://<уведомления>/...`. Во
втором файле хранится токен маршрута мониторинга, который не даёт прав
публикации или подписания. Для webhook без токена уберите `LoadCredential`
через локальный override и не создавайте файл токена.

```sh
sudo systemd-analyze verify /etc/systemd/system/rucm-monitor.service   /etc/systemd/system/rucm-monitor.timer
sudo systemctl daemon-reload
sudo systemctl start rucm-monitor.service
sudo journalctl -u rucm-monitor.service -n 50 --no-pager
sudo systemctl enable --now rucm-monitor.timer
systemctl list-timers rucm-monitor.timer
```

## 5. Проверка после установки

Запустите `release.py monitor` на рабочей станции с проверенными публичными
ключами. Убедитесь, что манифесты HTTPS совпадают с origin побайтно. Проверьте,
что `ssh -T rucm-deploy@<узел> id` отвергается принудительной командой.
Первый согласованный выпуск направьте в Experimental. Проверьте существующий
лаунчер до продвижения в Stable.

## 6. Резервное копирование и восстановление

Для согласованной копии временно уберите SSH-ключ из
`/etc/ssh/rucm-authorized/rucm-deploy` и дождитесь завершения любого
работающего `publish-cdn`. Проверьте конфигурацию до повторного разрешения
публикаций.

```sh
BACKUP="/var/backups/rucm-engine-$(date -u +%Y%m%dT%H%M%SZ)"
sudo install -d -o root -g root -m 0700 "$BACKUP"
sudo rsync -aHAX --numeric-ids --exclude=.publish.lock   /var/www/rucm-distribution/engine/ "$BACKUP/engine/"
sudo rsync -aHAX --numeric-ids /var/lib/rucm-release/history/ "$BACKUP/history/"
sudo cp -a /etc/rucm-release/archive-public.pem   /etc/rucm-release/manifest-public.pem "$BACKUP/"
sudo sh -c 'cd "$1" && find engine history -type f -print0 | sort -z | xargs -0 -r sha256sum > SHA256SUMS' sh "$BACKUP"
sudo sh -c 'cd "$1" && sha256sum -c SHA256SUMS' sh "$BACKUP"
```

При аварии сначала проверьте контрольные суммы копии и подписи манифестов и
архивов в отдельном каталоге. Восстановите отсутствующие immutable ZIP, сохраняя
уже имеющиеся файлы для сравнения:

```sh
sudo rsync -aHAX --numeric-ids --ignore-existing "$BACKUP/engine/packages/"   /var/www/rucm-distribution/engine/packages/
sudo rsync -aHAX --numeric-ids --ignore-existing "$BACKUP/history/"   /var/lib/rucm-release/history/
```

Побайтно идентичную копию актуального манифеста можно вернуть только при
доказанном совпадении актуальных sequence и SHA с последним выпуском. Если
публикация уже видна игрокам или последний номер неизвестен, установите
наибольший опубликованный sequence по сохранённой истории и снимкам CDN.
Согласуйте состояние origin и выпустите новый подписанный манифест с большим
номером. Не копируйте старый Stable поверх более нового. Для штатного отката
используйте `release.py rollback` и отдельное подтверждение Stable.
