# Выпуск RuCM Enhanced Engine

Движок собирается на GitHub в `flex5hybrid/RobustToolbox` с ветки
`rucm/enhanced-engine`. Инструмент выпуска находится в
`flex5hybrid/SS14.RuCM.Launcher`, ветка `rucm/distribution`.
Совместимость текущей линии — `297.0.1`. Тег вида
`rucm-297.0.1-rucm.3` должен совпасть с `RuCMBuildId` в клиенте. Теги
этого формата запускают RuCM CI. Унаследованные теги `v*` зарезервированы
для отдельного upstream-процесса.

## Рабочая станция владельца

Нужны .NET 10, Python 3.11+, OpenSSL 3 и OpenSSH. Один раз
соберите только CLI через `dotnet build RuCm.ManifestTool -c Release`.
Укажите абсолютные пути в переменных окружения.

| Переменная | Назначение |
| --- | --- |
| `RUCM_MANIFEST_TOOL` | Собранная `RuCm.ManifestTool.dll` |
| `RUCM_ARCHIVE_PUBLIC`, `RUCM_MANIFEST_PUBLIC` | Действующие публичные PEM, сверенные с доверенными ключами выпущенного лаунчера |
| `RUCM_ARCHIVE_PRIVATE`, `RUCM_MANIFEST_PRIVATE` | Пути к действующим закрытым PEM в доверенном контуре владельца |
| `RUCM_DEPLOY_HOST` | `rucm-deploy@имя-узла` с проверенным ключом хоста в `known_hosts` |

Закрытый ключ архива требуется только для подписи новой сборки. Продвижение,
откат и продление используют существующую подпись архива. Передавайте пути к
ключам только процессам подписания на доверенной машине. Для отправки уже
подписанного пакета и мониторинга достаточно публичных ключей. Ограничьте
права на локальные каталоги подготовки и храните сведения о GitHub run,
исходном коммите, SHA архива и подтверждённом SHA манифеста в журнале выпуска.

## Новый выпуск и Experimental

1. Обновите клиентский идентификатор, дождитесь CI ветки и поставьте тег
   `rucm-<BuildId>` на проверенный коммит. Workflow поддерживает и ручной
   запуск. До запуска первого CI коммит маркировки `309747c2037a34f7d15b8eedd8f996484d09a486`
   и сам workflow должны быть доступны в ветке. Для ручного запуска сначала
   добавьте тот же файл workflow в default branch репозитория движка, затем
   выберите `rucm/enhanced-engine` в интерфейсе GitHub Actions или используйте
   `gh workflow run rucm-engine.yml --ref rucm/enhanced-engine -R flex5hybrid/RobustToolbox`.
2. Проверьте run и полный SHA исходного коммита. Выполните из репозитория лаунчера:

   ```powershell
   python -B DistributionOps/release.py fetch --run $Run --commit $Commit --output unsigned
   python -B DistributionOps/release.py experimental --run $Run --commit $Commit --artifact unsigned --output experimental-ready --dry-run
   python -B DistributionOps/release.py experimental --run $Run --commit $Commit --artifact unsigned --output experimental-ready
   python -B DistributionOps/release.py publish experimental --bundle experimental-ready --dry-run
   python -B DistributionOps/release.py publish experimental --bundle experimental-ready --approve $ReviewedManifestSha256
   ```

3. Руководитель проекта проверяет номер, BuildId и SHA, который подтверждает
   перед отправкой. Защитите ветку движка и шаблон тега `rucm-*` правилами
   GitHub. Разрешайте отправку только владельцу ключа развёртывания.
4. Проверьте установку через существующий лаунчер в Experimental. Сверьте
   номер публикации и BuildId в журналах, заголовок окна и вход на доверенный
   сервер.

## Продвижение, откат и продление

```powershell
python -B DistributionOps/release.py promote --output stable-ready --dry-run
python -B DistributionOps/release.py promote --output stable-ready
python -B DistributionOps/release.py publish stable --bundle stable-ready --approve $ReviewedManifestSha256

python -B DistributionOps/release.py rollback --manifest previous-stable.json --output rollback-ready
python -B DistributionOps/release.py publish stable --bundle rollback-ready --approve $ReviewedManifestSha256

python -B DistributionOps/release.py renew stable --days 14 --output renewed-stable
python -B DistributionOps/release.py publish stable --bundle renewed-stable --approve $ReviewedManifestSha256
```

Для отката возьмите точную сохранённую копию прежнего подписанного Stable из
истории, доступной администратору. Старый манифест служит источником сведений
об архиве. Публикуется новый манифест со следующим номером. Продление действует
так же и поддерживает оба канала. Dry-run оставляет только вывод, читает текущий
CDN и сервер, проверяет входные данные и вычисляет следующий номер. Срок
действия можно задать от 1 до 30 дней.

## Настройка приёмника после отдельной приёмки

Точные команды, обязательное отдельное утверждение Stable и права на каталог
утверждений описаны в [инструкции Debian 12](DEBIAN12.md). Опциональная
переменная GH_TOKEN даёт только чтение GitHub Actions, если его API требует
авторизацию. При подготовке Experimental инструмент заново скачивает
артефакт и сверяет внешний SHA‑256 из API GitHub перед локальным подписанием.
Артефакт ветки приёмки можно скачать для проверки, но выпустить в production
через команду experimental нельзя.

Сначала проверьте всю цепочку на изолированном стенде. Действующие
`stable/manifest.json` и `experimental/manifest.json` должны существовать на
origin и побайтно совпадать с HTTPS. Перед подключением приёмника администратор
сохраняет оба файла и предыдущие подписанные публикации в резервной копии.

- Создайте отдельную учётную запись `rucm-deploy` без sudo, входа по паролю,
  интерактивного доступа и других SSH-ключей. Конфигурацию SSH, скрипты,
  двоичные файлы ManifestTool и публичные PEM установите под владельцем root.
  У аккаунта должны быть права чтения этих файлов и право записи только в
  `engine/packages`, `engine/stable`, `engine/experimental`, заранее созданный
  `engine/.publish.lock` и закрытый каталог истории. Корень `engine` должен
  оставаться недоступным на запись. Историю храните вне web root с режимом
  `0700`, пакеты и опубликованные манифесты должны быть доступны веб-серверу
  на чтение. Для блокировки и атомарного rename используйте локальную файловую
  систему origin. Несколько origin допускаются только после отдельного
  проектирования общей блокировки и репликации.
- Ограничьте ключ в управляемом администратором `authorized_keys` строкой
  ниже. Подставьте проверенный **публичный SSH-ключ развёртывания**. Путь,
  HOME аккаунта и конфигурация SSH должны исключать замену ограничений
  самим аккаунтом. Для cron/сервиса используйте отдельного читателя.

  ```text
  restrict,command="/usr/bin/timeout 210 /usr/bin/python3 -B /opt/rucm-release/ops/receive.py --tool /opt/rucm-release/tool/RuCm.ManifestTool.dll --root /var/www/rucm-distribution/engine --history /var/lib/rucm-release/history --archive-public /etc/rucm-release/archive-public.pem --manifest-public /etc/rucm-release/manifest-public.pem --stable-approvals /var/lib/rucm-release/stable-approvals" ssh-ed25519 <public-key>
  ```

- Установите срок кэширования манифестов близким к нулю или включите
  обязательную перепроверку. Для `packages/<sha256>.zip` допустим длительный
  immutable cache, для ответов 404 на пакеты отключите отрицательное
  кэширование. В веб-каталоге отдавайте только штатные URL. Не открывайте
  листинг, файлы блокировки и временные файлы. Маршрут `/fork/rumc/` не участвует
  в настройке.
- После приёмки все публикации должны проходить через один приёмник. Под
  блокировкой он проверяет Ed25519, SHA и следующий sequence, сохраняет
  предыдущий манифест в закрытую историю и атомарно заменяет текущий только
  после проверки ZIP по HTTPS. Имеющийся пакет с тем же именем проверяется
  и используется повторно. Архивы предыдущих версий сохраняются.

## Мониторинг и диагностика

`python -B DistributionOps/release.py monitor` проверяет оба канала с
публичными ключами, скачивает и проверяет архивы, сверяет `build.engine_version`
из `https://play.rumc.dev/info` и сообщает об истечении срока за 72, 48 и 24 часа.
Ошибки дают ненулевой код завершения. После приёмки установите прилагаемые
`rucm-monitor.service` и `rucm-monitor.timer`, включите таймер. Настройте HTTPS webhook в соответствии с инструкцией Debian 12.
Сервис хранит состояние предупреждений, подавляет дубликаты и отправляет
уведомление о восстановлении. Приёмник webhook должен учитывать
Idempotency-Key. Монитор только читает данные.

Если провалился CI, проверьте выбранный SDK, версию Python, доступность
submodule, тесты и зависимость, указанную в ошибке drift. Файл
`Tools/rucm-win-x64-dependencies.json` фиксирует версии и хэши NuGet пакетов
клиентской сборки. Обновляйте его только после повторяемого восстановления
графа win-x64 и проверки diff. Проверка артефакта ищет ключевые файлы, PEM и
известные форматы токенов. Основная мера против утечки — полный запрет передачи
ключей в CI. Если забыли скачать артефакт до истечения retention, повторите
проверенную сборку и проверьте новый run.

Если отправка оборвалась, сначала запустите мониторинг и сравните текущий
HTTPS-манифест с одобренным. Тот же пакет и тот же манифест можно безопасно
проверить повторным запуском команды. При конфликте номера заново получите
текущее состояние, пересоздайте манифест и получите новое подтверждение.
Если ZIP появился, а манифест остался прежним, предыдущий выпуск остаётся
действующим. Если HTTPS и origin разошлись, разберите конфигурацию кэша и
содержимое origin. Если выпуск уже виден игрокам и его нужно отменить,
используйте управляемый откат с увеличением sequence.

## Повторение интеграционных испытаний

Запустите из корня репозитория с .NET 10, Python 3.13 и OpenSSL 3:

```powershell
python -B DistributionOps/integration_lab.py .
```

Для проверки обрыва непосредственно в SSH установите тестовые зависимости
в отдельное виртуальное окружение и запустите тот же стенд:

```powershell
python -m venv .venv-rucm-lab
.venv-rucm-lab/Scripts/python.exe -m pip install -r DistributionOps/ssh-lab-requirements.txt
$env:RUCM_TEST_SSH = '1'
.venv-rucm-lab/Scripts/python.exe -B DistributionOps/integration_lab.py .
Remove-Item Env:RUCM_TEST_SSH
```

Стенд использует loopback, временный CA и отдельные одноразовые ключи
Ed25519. Он проверяет подписи, цепочку TLS и имя узла. Системное хранилище
сертификатов не меняется. Опциональный SSH-сервер проверяет ключ клиента,
а клиент закрепляет ключ тестового хоста. Конфигурацию системного OpenSSH
на Debian проверьте отдельно по инструкции установки.
