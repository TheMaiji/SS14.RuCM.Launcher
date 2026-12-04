# Production-приёмка RuCM Phase V

4 декабря 2026 года Experimental №2 опубликован через отдельную учётную
запись `rucm-deploy`, Unix-сокет и `rucm-publish` на Debian 13 (trixie).
Публикация выполнена после утверждения подписанного манифеста.
Владелец подтвердил успешный вход в игровой раунд на
`297.0.1-rucm.3` через Experimental №2 с действующим лаунчером.

| Объект | Значение |
| --- | --- |
| Исходный коммит движка | [0aa9afc9c2738afb63a7adffa95b3048286d1dff](https://github.com/flex5hybrid/RobustToolbox/commit/0aa9afc9c2738afb63a7adffa95b3048286d1dff) |
| Инфраструктура на момент публикации | [e56f7eaa69ba6b05f75cbfa308aea940966d3bf4](https://github.com/flex5hybrid/SS14.RuCM.Launcher/commit/e56f7eaa69ba6b05f75cbfa308aea940966d3bf4) |
| GitHub Actions | [RuCM Engine CI №4](https://github.com/flex5hybrid/RobustToolbox/actions/runs/47243019838), 5 137 успешных тестов |
| Совместимость | `297.0.1` |
| Experimental №2, SHA-256 манифеста | `6a1d504ceb50c6d8af8c5e5228bb05d5b485a34989c3031398e3d90d4589cbb5` |
| Experimental №2, SHA-256 ZIP | `5b59d99054d1450cbe59bbb604d80ef8af616eb25f17bb71c71becc5221c71a2` |
| Stable №4, SHA-256 манифеста | `f5c4dd0c7eb157272f08e0c5f9bef6ab31f54f7be82178a8c21dc41b55c54395` |
| Stable №4, SHA-256 ZIP | `acd4cf3dd6e698d66a814f9009aa8f2e3897b507c747ba114367d8fb1583bbf0` |

Перед изменением прав создана и сверена резервная копия origin.
Проверки на production подтвердили отказ при попытке запуска произвольной
SSH-команды, неполном запросе и неверной подписи. После публикации SHA
соответствовали origin и HTTPS. Stable №4 остался на `297.0.1-rucm.2`.
История сохранила подписанный манифест Experimental №1.

Мониторинг origin работает в режиме journald. Подключение согласованного
канала Discord и контрольная доставка остаются открытой задачей. Порядок
проверки получателя и переключения описан в [сценарии Debian 13](DEBIAN13.md#5-мониторинг-и-оставшаяся-настройка-discord).
Штатные операции приведены в [инструкции выпуска](README.md).
