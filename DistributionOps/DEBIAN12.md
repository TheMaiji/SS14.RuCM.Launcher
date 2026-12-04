# RuCM Phase V на Debian 12

Выполнять на целевом хосте только после отдельного разрешения. Сценарий
использует существующий единственный origin и маршрут `/engine/`.
Конфигурация `/fork/rumc/` и игровой сервер в процедуре не участвуют.

Данные идут по SSH от `rucm-deploy` в Unix-сокет systemd. Отдельный процесс
`rucm-publish` принимает только байты, целиком сохраняет их в приватном
временном каталоге и повторно проверяет подписи и SHA-256. Полномочия
записи в origin и историю есть только у издателя и администратора.
Stable дополнительно требует файл утверждения, недоступный на запись
обеим служебным учётным записям.

## 1. Подготовить программу и публичные ключи

Используйте проверенный checkout лаунчера. Соберите только инструмент под
архитектуру origin. Для amd64:

```sh
dotnet publish RuCm.ManifestTool/RuCm.ManifestTool.csproj   -c Release -r linux-x64 --self-contained false -o ./manifest-tool-linux-x64
```

На Debian 12 из административного сеанса:

```sh
sudo apt-get update
sudo apt-get install --yes ca-certificates curl openssh-server python3 rsync acl
tmpdeb=$(mktemp -d)
curl --fail --silent --show-error --proto '=https'   https://packages.microsoft.com/config/debian/12/packages-microsoft-prod.deb   -o "$tmpdeb/packages-microsoft-prod.deb"
sudo dpkg -i "$tmpdeb/packages-microsoft-prod.deb"
rm "$tmpdeb/packages-microsoft-prod.deb"
rmdir "$tmpdeb"
sudo apt-get update
sudo apt-get install --yes dotnet-runtime-10.0
dotnet --list-runtimes

sudo install -d -o root -g root -m 0755 /opt/rucm-release/ops /opt/rucm-release/tool /etc/rucm-release
sudo rsync -rt --chown=root:root --chmod=D755,F644   manifest-tool-linux-x64/ /opt/rucm-release/tool/
sudo install -o root -g root -m 0644 DistributionOps/release.py DistributionOps/receive.py   DistributionOps/publisher.py DistributionOps/preflight.py DistributionOps/notify.py   /opt/rucm-release/ops/
sudo install -o root -g root -m 0644 archive-public.pem manifest-public.pem /etc/rucm-release/
```

Сверьте два публичных PEM с ключами действующего лаунчера. Закрытые PEM
подписи остаются на рабочей станции владельца.

## 2. Остановить старый способ записи, проверить origin и сделать копию

Если старый способ публикации уже установлен, сначала отключите его SSH-ключ
и дождитесь завершения текущих издателей. Не отключайте основной SSH и веб-сервер.
Проверьте, что после замены вы сможете восстановить административный доступ.
Во время резервного копирования и смены прав не выполняйте другие операции
публикации. Команды в блоке рассчитаны на shell, который останавливается при
ошибке.

```sh
set -eu
ENGINE=/var/www/rucm-distribution/engine
HISTORY=/var/lib/rucm-release/history
sudo env RUCM_MANIFEST_TOOL=/opt/rucm-release/tool/RuCm.ManifestTool.dll   RUCM_ARCHIVE_PUBLIC=/etc/rucm-release/archive-public.pem   RUCM_MANIFEST_PUBLIC=/etc/rucm-release/manifest-public.pem   /usr/bin/python3 -EsB /opt/rucm-release/ops/preflight.py     --root "$ENGINE" --stable-sequence 4 --experimental-sequence 1

BACKUP="/var/backups/rucm-engine-$(date -u +%Y%m%dT%H%M%SZ)"
sudo install -d -o root -g root -m 0700 "$BACKUP"
sudo rsync -aHAX --numeric-ids --exclude=.publish.lock "$ENGINE/" "$BACKUP/engine/"
if sudo test -d "$HISTORY"; then
  sudo rsync -aHAX --numeric-ids "$HISTORY/" "$BACKUP/history/"
else
  sudo install -d -o root -g root -m 0700 "$BACKUP/history"
fi
sudo cp -a /etc/rucm-release/archive-public.pem /etc/rucm-release/manifest-public.pem "$BACKUP/"
sudo sh -c 'cd "$1" && find engine history -type f -print0 | sort -z | xargs -0 -r sha256sum > SHA256SUMS' sh "$BACKUP"
sudo sh -c 'cd "$1" && sha256sum -c SHA256SUMS' sh "$BACKUP"
printf 'Verified backup: %s\n' "$BACKUP"
```

Числа 4 и 1 — исходное утверждённое состояние. Если проверка обнаружит
новый номер, истёкший манифест, разницу origin и CDN, несовпадение
совместимости или повреждение пакета, разберите причину до смены прав.
Меняйте ожидаемые номера только после подтверждения новой исходной точки.
Preflight проверяет подписи Ed25519, SHA‑256, сроки, origin, HTTPS и
совместимость с `/info` доверенного сервера.

## 3. Создать изолированные учётные записи и выдать права

Создайте отсутствующие записи. Если `rucm-deploy` уже существовал, проверьте
его домашний каталог, группы, правила sudo и все старые SSH-ключи. Доступ
обеих служб к посторонним группам уберите до подключения.

```sh
set -eu
ENGINE=/var/www/rucm-distribution/engine
getent passwd rucm-deploy >/dev/null || sudo adduser --system --group --no-create-home   --home /nonexistent --shell /bin/sh rucm-deploy
getent passwd rucm-publish >/dev/null || sudo adduser --system --group --no-create-home   --home /nonexistent --shell /usr/sbin/nologin rucm-publish
id rucm-deploy
id rucm-publish
sudo install -d -o root -g root -m 0755 /var/lib/rucm-release /etc/ssh/rucm-authorized
sudo install -d -o rucm-publish -g rucm-publish -m 0700 /var/lib/rucm-release/history
sudo install -d -o root -g rucm-publish -m 0750 /var/lib/rucm-release/stable-approvals
history=/var/lib/rucm-release/history
unexpected=$(sudo find "$history" -xdev \( ! -type d ! -type f -o -type f -links +1 \) -print -quit)
test -z "$unexpected"
sudo find "$history" -xdev -type d -exec setfacl -b -k {} + \
  -exec chown rucm-publish:rucm-publish {} + -exec chmod 0700 {} +
sudo find "$history" -xdev -type f -exec setfacl -b {} + \
  -exec chown rucm-publish:rucm-publish {} + -exec chmod 0600 {} +
sudo chown root:root "$ENGINE"
sudo chmod 0755 "$ENGINE"
for entry in stable experimental packages; do
  dir="$ENGINE/$entry"
  sudo test -d "$dir"
  sudo test ! -L "$dir"
  unexpected=$(sudo find "$dir" -xdev -mindepth 1 \( ! -type f -o -links +1 \) -print -quit)
  test -z "$unexpected"
  sudo setfacl -b -k "$dir"
  sudo chown rucm-publish:rucm-publish "$dir"
  sudo chmod 0755 "$dir"
  sudo find "$dir" -xdev -mindepth 1 -type f -exec setfacl -b {} +     -exec chown root:root {} + -exec chmod 0644 {} +
  sudo -u rucm-deploy test ! -w "$dir"
  sudo -u rucm-publish test -w "$dir"
done
sudo test ! -L "$ENGINE/.publish.lock"
sudo touch "$ENGINE/.publish.lock"
sudo setfacl -b "$ENGINE/.publish.lock"
sudo chown rucm-publish:rucm-publish "$ENGINE/.publish.lock"
sudo chmod 0600 "$ENGINE/.publish.lock"
sudo -u rucm-deploy test ! -w "$ENGINE"
sudo -u rucm-deploy test ! -w "$ENGINE/stable/manifest.json"
sudo -u rucm-deploy test ! -w "$ENGINE/experimental/manifest.json"
sudo -u rucm-deploy test ! -w "$ENGINE/.publish.lock"
sudo -u rucm-deploy test ! -r /var/lib/rucm-release/history
sudo -u rucm-publish test ! -w /var/lib/rucm-release/stable-approvals
sudo -u rucm-publish test ! -w /opt/rucm-release/ops
```

Издатель может заменить манифест в своём каталоге атомарным rename, даже
когда существующий файл принадлежит root. Ранее размещённые ZIP остаются
доступны по HTTPS. Проверьте, что веб-сервер закрывает скрытые и временные
файлы, не показывает листинг, регулярно перепроверяет манифесты и не
кэширует 404 пакета. Содержимое `/fork/rumc/` не меняйте.

## 4. Установить ограничения SSH и systemd

```sh
sudo install -o root -g root -m 0644 DistributionOps/rucm-publish.socket   DistributionOps/rucm-publish@.service /etc/systemd/system/
sudo systemd-analyze verify /etc/systemd/system/rucm-publish.socket   /etc/systemd/system/rucm-publish@.service
{ printf 'restrict '; cat deployment-transport.pub; }   | sudo tee /etc/ssh/rucm-authorized/rucm-deploy >/dev/null
sudo chmod 0644 /etc/ssh/rucm-authorized/rucm-deploy

sudo tee /etc/ssh/sshd_config.d/70-rucm-release.conf >/dev/null <<'EOF'
Match User rucm-deploy
    AuthorizedKeysFile /etc/ssh/rucm-authorized/%u
    AuthenticationMethods publickey
    PubkeyAuthentication yes
    PasswordAuthentication no
    KbdInteractiveAuthentication no
    PermitTTY no
    PermitUserRC no
    DisableForwarding yes
    ForceCommand /usr/bin/timeout --kill-after=5s 205s /usr/bin/python3 -EsB /opt/rucm-release/ops/receive.py --socket /run/rucm-release/publish.sock
Match all
EOF
sudo /usr/sbin/sshd -t
sudo /usr/sbin/sshd -T -C user=rucm-deploy,host=localhost,addr=127.0.0.1   | grep -E 'forcecommand|disableforwarding|authorizedkeysfile|authenticationmethods|permittty'
sudo systemctl daemon-reload
sudo systemctl enable --now rucm-publish.socket
sudo systemctl reload ssh
sudo stat -c '%U:%G %a %n' /run/rucm-release/publish.sock
```

Ожидается `root:rucm-deploy 660`. С рабочей станции проверьте, что
`ssh -T rucm-deploy@<origin> id` отвергнут. Сеанс с пустым входом
`ssh -T rucm-deploy@<origin> </dev/null` должен получить отказ о некорректном
запросе. Повторите preflight. Эти проверки не публикуют манифест.
Журнал издателя доступен командой
`sudo journalctl -u 'rucm-publish@*' -n 100 --no-pager`.

Отдельное утверждение Stable (только когда владелец одобрил конкретный
подписанный манифест):

```sh
printf 'Утверждённый SHA-256 манифеста Stable: '
read -r SHA
printf '%s\n' "$SHA" | grep -Eq '^[a-f0-9]{64}$' &&
  sudo install -o root -g rucm-publish -m 0640 /dev/null     "/var/lib/rucm-release/stable-approvals/$SHA.approved"
```

Издатель проверяет утверждение на тех же байтах манифеста перед работой с
пакетом и повторно под блокировкой перед заменой Stable. Команде
`release.py publish stable --approve` передаётся этот же SHA. Установка
приёмника и выпуск Experimental не требуют создания файла утверждения.

## 5. Подключить мониторинг и Discord

```sh
sudo install -o root -g root -m 0644 DistributionOps/rucm-monitor.service   DistributionOps/rucm-monitor.timer /etc/systemd/system/
sudo install -o root -g root -m 0600 /dev/null /etc/rucm-release/monitor.env
sudoedit /etc/rucm-release/monitor.env
```

Для Discord укажите `RUCM_ALERT_FORMAT=discord` в `monitor.env` и сохраните
URL входящего Discord webhook в файле `/etc/rucm-release/discord-webhook`
с режимом `0600`. Не вставляйте URL в журнал, git, командную строку или
общий чат. Для проверки получателя достаточно GET без отправки сообщения:

```sh
sudo install -o root -g root -m 0600 /dev/null /etc/rucm-release/discord-webhook
sudoedit /etc/rucm-release/discord-webhook
printf 'Утверждённый ID канала Discord: '
read -r CHANNEL_ID
sudo systemd-run --wait --pipe --collect --uid=rucm-publish   --property=LoadCredential=discord-webhook:/etc/rucm-release/discord-webhook   /usr/bin/python3 -EsB /opt/rucm-release/ops/notify.py --check-discord "$CHANNEL_ID"
sudo install -d -o root -g root -m 0755 /etc/systemd/system/rucm-monitor.service.d
sudo tee /etc/systemd/system/rucm-monitor.service.d/discord.conf >/dev/null <<'EOF'
[Service]
LoadCredential=discord-webhook:/etc/rucm-release/discord-webhook
EOF
sudo systemctl daemon-reload
sudo systemd-analyze verify /etc/systemd/system/rucm-monitor.service   /etc/systemd/system/rucm-monitor.timer
sudo systemctl start rucm-monitor.service
sudo journalctl -u rucm-monitor.service -n 50 --no-pager
sudo systemctl enable --now rucm-monitor.timer
systemctl list-timers rucm-monitor.timer
```

Для прежнего JSON-приёмника вместо Discord укажите `RUCM_ALERT_URL`.
Если его endpoint требует токен, задайте
`LoadCredential=webhook-token:/etc/rucm-release/webhook-token` в drop-in.
Для Discord адаптер передаёт `content`, отключает mentions и запрашивает
подтверждение `wait=true`. SQLite подавляет повтор при неизменном
состоянии. Если Discord принял сообщение, но ответ потерялся до сохранения
состояния, прямой Discord webhook может вывести повтор. Для строгой
дедупликации в этом случае используйте существующий JSON-релей, который
атомарно хранит `Idempotency-Key`.

## 6. Кандидат 297.0.1-rucm.3 и действия при отказе

На рабочей станции владельца после разрешения используйте проверенный
GitHub run и точный полный коммит из отчёта. Подготовьте **Experimental**,
сначала без подписания для проверки номера. Новый номер определяется по
актуальному подписанному манифесту. При исходном Experimental №1 он будет
№2. До подтверждения не переходите к командам подписания и публикации.

```sh
python3 -B DistributionOps/release.py fetch --run "$RUCM_RUN" --commit "$RUCM_COMMIT" --output rucm3-unsigned
python3 -B DistributionOps/release.py experimental --run "$RUCM_RUN" --commit "$RUCM_COMMIT"   --artifact rucm3-unsigned --output rucm3-experimental --dry-run
python3 -B DistributionOps/release.py experimental --run "$RUCM_RUN" --commit "$RUCM_COMMIT"   --artifact rucm3-unsigned --output rucm3-experimental
python3 -B DistributionOps/release.py publish experimental --bundle rucm3-experimental --dry-run
python3 -B DistributionOps/release.py publish experimental --bundle rucm3-experimental --approve "$RUCM_REVIEWED_MANIFEST_SHA"
```

Проверьте журналы текущего лаунчера, заголовок клиента и вход на сервер.
Сверьте SHA и номер Stable с сохранённым снимком. После неизвестного
результата SSH сначала проверьте HTTPS, затем повторите ту же одобренную
отправку. Успех подтверждается совпадением опубликованного манифеста и
проверкой архива. Сценарий кандидата заканчивается на Experimental.

При аварии остановите `rucm-publish.socket`, дождитесь завершения активных
экземпляров `rucm-publish@*.service` и проверьте резервную копию. Восстановите
отсутствующие архивы без перезаписи, назначив публичные права только копиям
проверенных архивов:

```sh
sudo systemctl stop rucm-publish.socket
sudo systemctl list-units 'rucm-publish@*.service'
sudo sh -c 'cd "$1" && sha256sum -c SHA256SUMS' sh "$BACKUP"
sudo rsync -rt --omit-dir-times --ignore-existing "$BACKUP/engine/packages/"   /var/www/rucm-distribution/engine/packages/
sudo rsync -rt --omit-dir-times --ignore-existing --chown=rucm-publish:rucm-publish "$BACKUP/history/"   /var/lib/rucm-release/history/
```

Каталоги и файл блокировки должны сохранить владельца `rucm-publish`.
Возвращайте манифест из копии побайтно только если он соответствует
последней видимой публикации. Для отката опубликованного релиза выпускайте
новый подписанный манифест со следующим номером. Перед включением сокета
повторите preflight с фактическими ожидаемыми номерами.
