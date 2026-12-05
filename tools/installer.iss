; Установщик EliteSIP для Windows.
;
; Собирается релизным скриптом:
;   iscc /DAppVersion=<версия> /DPublishDir=<каталог> /O<куда> installer.iss
;
; ------------------------------------------------------------------------------
; Почему помашинная установка, а не в профиль пользователя
; ------------------------------------------------------------------------------
;
; Аудит 9 сентября 2026 решил ставить в профиль (`%LOCALAPPDATA%\Programs`), чтобы
; обновление не просило UAC. Решение отменено 10 сентября: машины заказчика заперты
; политикой ограниченного использования программ (SRP) — уровень по умолчанию
; «Запрещено», и три правила пути с уровнем «Неограниченный»:
;
;   C:\Program Files\      C:\Program Files (x86)\      C:\Windows
;
; В профиле пользователя приложение не запустилось бы вовсе. Довод аудита при этом
; никуда не делся — оператор прав не имеет, — но решается он не местом установки, а
; задачей планировщика от SYSTEM (см. ниже).
;
; Инструкция заказчика («запрет на запуск и установку ПО на ПК») предписывает
; ставить всё ПО до включения блокировки. Отсюда `PrivilegesRequired=admin`: этот
; установщик проходит на этапе подготовки машины или под администратором позже.

#define AppName "EliteSIP"
#define AppPublisher "EliteSIP"
#define AppExe "EliteSIP.App.exe"
#define UpdaterExe "EliteSIP.Updater.exe"

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

#ifndef PublishDir
  #error PublishDir не задан: установщик собирается только релизным скриптом
#endif

; Заводская настройка обязана лежать в публикации, и сборка без неё
; останавливается.
;
; Цена её отсутствия выяснена дорого — половиной дня разбора 10 сентября 2026.
; Выпуск без этого файла ставится и работает: софтфон звонит, настройки
; правятся, ничего не падает. Не работает только линия панели — и узнать об
; этом можно лишь на **чистой** машине, где мастер первого запуска не даст
; ввести ключ. На машине, где файл когда-то положили руками, всё выглядит
; исправным: сброс его не стирает, и ключ вводится как ни в чём не бывало.
;
; То есть ошибка не видна ни сборщику, ни тому, кто проверяет на своей машине,
; — она видна только оператору на новом рабочем месте. Поэтому здесь стоит
; отказ сборки, а не предупреждение.
#if !FileExists(AddBackslash(PublishDir) + "provisioning.json")
  #error В публикации нет provisioning.json — линия панели, активация по ключу и обновления были бы выключены. Положите файл в каталог публикации.
#endif

[Setup]
; Идентификатор постоянен на всю жизнь продукта: по нему Windows понимает, что
; ставится не вторая копия, а новая версия той же программы. Менять его нельзя —
; поменянный оставит на машине две записи в «Программах и компонентах».
AppId={{7E3A9C41-5B2D-4F18-9A6E-C0D4B8E15A72}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
VersionInfoVersion={#AppVersion}

DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableDirPage=auto

; Права нужны: каталог назначения — `Program Files`, плюс правило межсетевого
; экрана и задача планировщика.
PrivilegesRequired=admin

; 64-разрядная установка на 64-разрядной системе. На 32-разрядной установщик
; уйдёт в `Program Files (x86)` — правило SRP есть и там.
ArchitecturesInstallIn64BitMode=x64compatible

OutputBaseFilename=EliteSIP-{#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

; Журнал установки всегда: %TEMP%\Setup Log <дата> #NNN.txt. По отметкам
; «Подготовка: …» в нём видно, на каком шаге ушло время, — без него жалобу
; «установщик висит» нечем разобрать (2 октября 2026).
SetupLogging=yes

; Закрыть работающий софтфон перед заменой файлов — иначе файлы заняты.
CloseApplications=no

; А вот поднимать его обратно установщик не должен, и это не оплошность.
;
; При обновлении установщик запущен обновляльщиком, то есть от SYSTEM в нулевом
; сеансе. Поднятое отсюда приложение оказалось бы там же: работающим, но
; невидимым — оператор решил бы, что софтфон пропал. Приложение поднимает
; обновляльщик с `--relaunch` в конце установки, маркером активного сеанса
; (см. `UserSession` и раздел [Run]).
RestartApplications=no

; Мьютекс на всё время установки. Приложение, увидев его, не запускается, а
; обновляльщик ждёт его исчезновения, прежде чем поднять софтфон: запуск
; посреди копирования занимал файлы, и тихая установка отменялась на первом
; же занятом (так 11 сентября 2026 сорвались 0.1.49–0.1.51). Глобальный —
; установщик обновления работает от SYSTEM в нулевом сеансе.
SetupMutex=EliteSIP.Setup,Global\EliteSIP.Setup

UninstallDisplayName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Registry]
; Чтобы политика QoS из раздела [Run] применялась и вне домена (см. там).
; При удалении не снимается: значение общее для машины, и на него может
; опираться чужая политика.
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\Tcpip\QoS"; \
    ValueType: string; ValueName: "Do not use NLA"; ValueData: "1"

[InstallDelete]
; Остатки встроенного рантайма от выпусков до 0.1.60.
;
; Не уборка ради порядка. Запускатель .NET, найдя `hostfxr.dll` рядом с exe,
; считает программу самодостаточной и берёт рантайм оттуда, а не из
; `Program Files\dotnet`, — со старыми библиотеками и конфигурацией, в которой
; их больше нет, программа не стартует. Наши библиотеки кладутся заново
; разделом [Files] ниже.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.deps.json"
Type: files; Name: "{app}\*.runtimeconfig.json"
; Ресурсы и служебный exe встроенного рантайма: живая машина после 0.1.60
; держала 16 русских ресурсов WPF 10.0.x и createdump.exe — старше рантайма
; из Program Files\dotnet. Своего каталога `ru` у выпуска нет.
Type: files; Name: "{app}\createdump.exe"
Type: files; Name: "{app}\is-*.tmp"
Type: filesandordirs; Name: "{app}\ru"
Type: filesandordirs; Name: "{app}\cs"
Type: filesandordirs; Name: "{app}\de"
Type: filesandordirs; Name: "{app}\es"
Type: filesandordirs; Name: "{app}\fr"
Type: filesandordirs; Name: "{app}\it"
Type: filesandordirs; Name: "{app}\ja"
Type: filesandordirs; Name: "{app}\ko"
Type: filesandordirs; Name: "{app}\pl"
Type: filesandordirs; Name: "{app}\pt-BR"
Type: filesandordirs; Name: "{app}\tr"
Type: filesandordirs; Name: "{app}\zh-Hans"
Type: filesandordirs; Name: "{app}\zh-Hant"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; \
    Excludes: "{#AppExe},{#UpdaterExe}"; \
    Flags: ignoreversion recursesubdirs createallsubdirs

; Запускаемые файлы — последними, после всех библиотек.
;
; Прежний софтфон на время установки переименован (см. `PrepareToInstall`), и
; пока нового exe нет, запустить нечего. Ляг новый exe первым, по алфавиту, —
; щелчок по ярлыку поднимал бы его посреди копирования, и он занимал бы
; ещё не заменённые библиотеки: живая проверка 11 сентября 2026 споткнулась
; ровно так на `hostfxr.dll`.
Source: "{#PublishDir}\{#UpdaterExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Dirs]
; Каталог обмена между приложением и обновляльщиком.
;
; Оператор пишет сюда скачанный установщик и отметку о согласии, SYSTEM отсюда
; читает. Права на запись для пользователей выданы намеренно, и это не дыра:
; обновляльщик не верит содержимому этого каталога — он сам проверяет подпись
; Ed25519 ключом из `Program Files`, куда оператор писать не может. Худшее, чего
; добьётся подделавший отметку, — установка нашего же подписанного выпуска.
;
; С 0.1.67 SYSTEM здесь только читает: ни журнала, ни удаления отметки. Каталог
; с такими правами оператор может подменить связкой, и любая запись или удаление
; от SYSTEM ушли бы в файл, выбранный им. Журнал обновляльщика и отметка
; «согласие обработано» живут в `{app}\updates` (см. `Paths` в обновляльщике).
Name: "{commonappdata}\{#AppName}"; Permissions: users-modify
Name: "{commonappdata}\{#AppName}\updates"; Permissions: users-modify

; Сюда обновляльщик переносит проверенный установщик перед запуском. Права
; обычные: писать может только администратор и SYSTEM — потому отсюда и
; запускается.
Name: "{app}\updates"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
; Ярлык на рабочем столе — как у прочего ПО в инструкции заказчика. Тип `LNK`
; удалён из назначенных типов файлов SRP, так что сам ярлык политикой не
; проверяется; проверяется цель, а она в разрешённом каталоге.
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Run]
; --- Правило межсетевого экрана -----------------------------------------------
;
; Без него первый же входящий вызов показал бы системный запрос, а оператор,
; которому нечего на него ответить, нажал бы «Отмена» — и SIP перестал бы
; принимать. Профиль `any`: инструкция заказчика переводит сеть в «Частные», но
; полагаться на это нельзя.
Filename: "{sys}\netsh.exe"; \
    Parameters: "advfirewall firewall add rule name=""{#AppName}"" dir=in action=allow program=""{app}\{#AppExe}"" enable=yes profile=any"; \
    Flags: runhidden; StatusMsg: "Правило межсетевого экрана..."

; --- Приоритет голоса в сети (QoS, с 0.1.73) ----------------------------------
;
; Без метки голос идёт в офисной сети наравне с загрузками и видео: на занятом
; канале это провалы и «робот», которые сеть не видит как потери. Пакеты
; помечаются по DSCP — коммутатор и маршрутизатор с QoS пропускают их первыми,
; без QoS метка ничего не меняет и ничего не ломает.
;
;   голос (RTP и RTCP, порты 16384–16483, см. RtpPortReservation) — EF, 46;
;   сигнализация SIP (на порты сервера 5060–5061)                — CS3, 24.
;
; Политикой Windows, а не из кода: метку на сокете Windows ставит только
; администратору, а оператор прав не имеет. Политика ставится здесь, с правами
; установщика, и действует на процесс по имени — переживает обновления.
; Сначала снимается прежняя — повторная установка не должна падать на дубле.
;
; «Do not use NLA»: без него локальная политика QoS на машине вне домена не
; применяется (так Windows ведёт себя с Vista), а машины заказчика в домене не
; все.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Get-NetQosPolicy -Name '{#AppName} *' -ErrorAction SilentlyContinue | Remove-NetQosPolicy -Confirm:$false; New-NetQosPolicy -Name '{#AppName} Voice' -AppPathNameMatchCondition '{#AppExe}' -IPProtocolMatchCondition UDP -IPSrcPortStartMatchCondition 16384 -IPSrcPortEndMatchCondition 16483 -DSCPAction 46 -NetworkProfile All | Out-Null; New-NetQosPolicy -Name '{#AppName} Signaling' -AppPathNameMatchCondition '{#AppExe}' -IPDstPortStartMatchCondition 5060 -IPDstPortEndMatchCondition 5061 -DSCPAction 24 -NetworkProfile All | Out-Null"""; \
    Flags: runhidden; StatusMsg: "Приоритет голоса в сети..."

; --- Задача планировщика ------------------------------------------------------
;
; Здесь и решается задача, ради которой всё это затевалось.
;
; Оператор не может ни писать в `Program Files`, ни повышать права, а обновление
; обязано проходить без него. Задача заводится один раз — сейчас, с правами
; администратора, — и дальше работает от SYSTEM. К процессам SYSTEM политика SRP
; не применяется, а сам обновляльщик к тому же лежит в разрешённом каталоге:
; работает при любом из двух условий.
;
; `/RU SYSTEM` — без пароля и без учётной записи с ним.
; `/SC MINUTE /MO 10` — опрос, а не запуск по требованию: запуск по требованию
; потребовал бы выдать оператору право на выполнение задачи, то есть править её
; список управления доступом. Обход дешевле: обновляльщик просыпается, видит, что
; отметки нет, и сразу выходит.
;
; Аргументов задача не принимает **намеренно**: аргументы, приходящие от того, кто
; её запускает, — это запуск произвольного кода с правами SYSTEM. Что делать,
; обновляльщик решает сам, прочитав подписанный манифест.
Filename: "{sys}\schtasks.exe"; \
    Parameters: "/Create /F /TN ""{#AppName}\Update"" /TR ""\""{app}\{#UpdaterExe}\"""" /SC MINUTE /MO 10 /RU SYSTEM /RL HIGHEST"; \
    Flags: runhidden; StatusMsg: "Задача обновления..."

; Настройки задачи — явно, а не по умолчанию `schtasks`.
;
; По умолчанию `schtasks` запрещает старт от батареи: на ноутбуке такты
; обновления просто пропускались, и выпуск не доезжал, пока машина не
; постоит в розетке. Срок в полчаса снимает зависший экземпляр сам: до 0.1.48
; такой висел сутками и отклонял все следующие такты — обновления переставали
; проверяться. `IgnoreNew` — второй экземпляр поверх идущего не нужен.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Set-ScheduledTask -TaskPath '\{#AppName}\' -TaskName Update -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 30)) | Out-Null"""; \
    Flags: runhidden; StatusMsg: "Настройки задачи обновления..."

; Право разбудить задачу — оператору.
;
; Такта в десять минут хватает, чтобы обновление не потерялось, но не хватает,
; чтобы оператор не заметил: согласившись, он ждал бы до десяти минут непонятно
; чего. Поэтому приложение будит задачу сразу, а для этого учётной записи нужно
; право на выполнение — по умолчанию его нет.
;
; Права ровно два: прочитать и выполнить. Изменить задачу оператор не может —
; иначе он подменил бы то, что запускается от SYSTEM, то есть получил бы полные
; права на машину в обход политики.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""$s = New-Object -ComObject Schedule.Service; $s.Connect(); $t = $s.GetFolder('\{#AppName}').GetTask('Update'); $t.SetSecurityDescriptor('D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;AU)', 0)"""; \
    Flags: runhidden; StatusMsg: "Права на задачу обновления..."

; Задача ремонта звука (с декабря 2026): перезапуск зависшей USB-гарнитуры.
;
; Оператор делал это руками — выключал и включал устройство в диспетчере, — а
; права на это есть только у администратора. Задача без триггеров: её будит
; приложение, когда гарнитура не отдаёт звук. Аргумент `--repair-audio` задан
; здесь, установщиком, и от того, кто будит, не приходит: что перезапускать и
; как часто, обновляльщик решает сам (см. `AudioRepair`). Права оператору —
; те же два, что на задачу обновления: прочитать и выполнить.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Register-ScheduledTask -Force -TaskPath '\{#AppName}\' -TaskName AudioRepair -Action (New-ScheduledTaskAction -Execute '{app}\{#UpdaterExe}' -Argument '--repair-audio') -Principal (New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest) -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 5)) | Out-Null"""; \
    Flags: runhidden; StatusMsg: "Задача ремонта звука..."

Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""$s = New-Object -ComObject Schedule.Service; $s.Connect(); $t = $s.GetFolder('\{#AppName}').GetTask('AudioRepair'); $t.SetSecurityDescriptor('D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;AU)', 0)"""; \
    Flags: runhidden; StatusMsg: "Права на задачу ремонта звука..."

; Запуск после установки — только при обычной установке. При обновлении
; (`/SILENT`) приложение поднимает обновляльщик сам, в сеансе оператора: то, что
; запущено отсюда под SYSTEM, оказалось бы в нулевом сеансе и никому не видно.
;
; `runasoriginaluser` обязателен и стоил проверки на живой машине.
;
; Без него Inno запускает программу с правами установщика, то есть от
; администратора, — и софтфон уходит в его профиль. Там нет ни настроек, ни
; заводского файла: приложение встречает мастером первого запуска и говорит, что
; заводская настройка не положена, хотя она лежит на месте. Оператор при этом
; входит потом в собственный профиль, где ничего не настроено, а работа админа
; в мастере пропадает целиком.
;
; `--after-setup`: установщик в этот момент ещё жив и держит свой мьютекс, а
; без ключа приложение приняло бы это за установку в разгаре и ушло.
Filename: "{app}\{#AppExe}"; Parameters: "--after-setup"; Description: "Запустить {#AppName}"; \
    Flags: nowait postinstall skipifsilent runasoriginaluser

; Подъём приложения после обновления — отсюда, а не из того обновляльщика,
; который установку начал.
;
; Тот обновляльщик до конца установки не доживает. Он запущен из `{app}` и
; держит файлы, которые установщик заменяет; диспетчер перезапуска
; (`CloseApplications=yes`) их освобождает, закрывая процесс, — то есть убивает
; того, кто ждал установщика, чтобы потом поднять софтфон. На живой машине
; 11 сентября 2026 журнал обновления так и обрывался на «взят выпуск»: выпуск
; вставал, а софтфон не поднимался до следующего входа в систему.
;
; Здесь запускается уже новый обновляльщик, после того как всё заменено, и
; ровно с одним поручением. От SYSTEM, как и установщик: только отсюда можно
; поднять программу в чужом сеансе, и только в сеансе оператора её увидят.
Filename: "{app}\{#UpdaterExe}"; Parameters: "--relaunch"; \
    Flags: nowait runhidden; Check: WizardSilent

; Применить настройки питания USB сразу через задачу SYSTEM.
Filename: "{sys}\schtasks.exe"; \
    Parameters: "/Run /TN ""{#AppName}\Update"""; \
    Flags: runhidden; StatusMsg: "Настройка питания USB-гарнитур..."

[UninstallRun]
; Софтфон закрывается первым, и это не вежливость.
;
; Он живёт в трее и переживает закрытие окон, а диспетчер перезапуска Windows
; его не уносит. Работающий процесс держит свои файлы, удаление их не трогает и
; молча оставляет — на живой машине после «Удалить» в каталоге оставалось
; почти три сотни файлов.
;
; Двумя заходами: сперва просьба закрыться, потом принуждение. Первая даёт
; снять регистрацию на АТС, вторая нужна на случай, если окна нет вовсе.
; Задача снимается первой: иначе обновляльщик проснётся по такту прямо посреди
; удаления и снова займёт файлы, которые мы только что освободили.
Filename: "{sys}\schtasks.exe"; \
    Parameters: "/Delete /F /TN ""{#AppName}\Update"""; \
    Flags: runhidden; RunOnceId: "RemoveUpdateTask"

; Одноразовая задача, которой обновляльщик ставит выпуск (с 0.1.48).
Filename: "{sys}\schtasks.exe"; \
    Parameters: "/Delete /F /TN ""{#AppName}\Install"""; \
    Flags: runhidden; RunOnceId: "RemoveInstallTask"

Filename: "{sys}\schtasks.exe"; \
    Parameters: "/Delete /F /TN ""{#AppName}\AudioRepair"""; \
    Flags: runhidden; RunOnceId: "RemoveAudioRepairTask"

Filename: "{sys}\taskkill.exe"; Parameters: "/IM ""{#UpdaterExe}"" /F"; \
    Flags: runhidden skipifdoesntexist; RunOnceId: "ForceUpdaterToClose"

; Сперва просьба закрыться — она даёт снять регистрацию на АТС.
Filename: "{sys}\taskkill.exe"; Parameters: "/IM ""{#AppExe}"""; \
    Flags: runhidden skipifdoesntexist; RunOnceId: "AskAppToClose"

; Пауза средствами PowerShell, а не `timeout`: тот под скрытым запуском без
; своей консоли отказывается работать.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -Command ""Start-Sleep -Seconds 4"""; \
    Flags: runhidden; RunOnceId: "WaitForAppToClose"

; Потом принуждение — на случай, если окна нет вовсе или оно не ответило.
Filename: "{sys}\taskkill.exe"; Parameters: "/IM ""{#AppExe}"" /F"; \
    Flags: runhidden skipifdoesntexist; RunOnceId: "ForceAppToClose"

Filename: "{sys}\netsh.exe"; \
    Parameters: "advfirewall firewall delete rule name=""{#AppName}"""; \
    Flags: runhidden; RunOnceId: "RemoveFirewallRule"

Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
    Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Get-NetQosPolicy -Name '{#AppName} *' -ErrorAction SilentlyContinue | Remove-NetQosPolicy -Confirm:$false"""; \
    Flags: runhidden; RunOnceId: "RemoveQosPolicy"

[UninstallDelete]
; Перенесённые установщики — наши файлы, и оставлять их незачем. Настройки,
; история и журнал живут в профиле пользователя и удалением программы не
; трогаются: переустановка не должна стирать рабочее место.
Type: filesandordirs; Name: "{app}\updates"
Type: files; Name: "{app}\{#AppExe}.updating"

[Code]
{
  Всё, что держит файлы программы, снимается до копирования, а не
  диспетчером перезапуска посреди него.

  Диспетчер перезапуска (`CloseApplications`) умеет закрыть окно, но не
  процесс без окна: обновляльщик и зависший прежний установщик он оставлял, и
  установщик упирался в занятый файл. В тихом режиме это окно «файл занят»
  в нулевом сеансе, которое некому закрыть, — так 11 сентября 2026 висела
  установка 0.1.47.

  Снимаются:
    - софтфон — принудительно: регистрацию он восстановит, поднявшись заново;
    - обновляльщик — до 0.1.48 он запускал установщик сам и ждал его, держа
      свои файлы и общие библиотеки .NET;
    - прежние установщики EliteSIP, кроме этого самого, — зависшие в нулевом
      сеансе от предыдущих попыток.
}
{
  Софтфон на время установки убирается с дороги переименованием.

  Закрыть его мало: закрытое окно оператор открывает снова через три секунды
  — ярлыком или кнопкой в панели задач, — и новый процесс занимает файлы,
  которые установщик ещё не заменил. Тихая установка на первом занятом файле
  отменяется: 11 сентября 2026 так сорвались 0.1.49–0.1.52 (родитель
  перезапущенного процесса в журнале — Explorer). Защита в самом приложении
  (мьютекс установки) есть только с 0.1.52, а обновляют и с более старых.

  Переименование работает для любой версии: запускать под прежним именем
  нечего, щелчок по ярлыку просто ничего не найдёт, пока идёт копирование.
  Windows разрешает переименовать и работающий exe, поэтому переименование
  идёт первым, до снятия процесса. Не встала установка — имя возвращается в
  `DeinitializeSetup`.
}
var
  AppMovedAside: Boolean;

function AppPath(): String;
begin
  Result := ExpandConstant('{app}\{#AppExe}');
end;

function MovedAsidePath(): String;
begin
  Result := ExpandConstant('{app}\{#AppExe}.updating');
end;

{
  .NET Desktop Runtime 10 — до всего остального.

  С 0.1.60 рантайм не едет внутри выпуска (было 316 файлов и 173 МБ в каждом
  обновлении). Ставится он в `Program Files\dotnet`, который SRP разрешает.

  Проверка идёт первой, до переименования софтфона и снятия процессов: не
  встал рантайм — установка отказывается, и на машине не тронуто ничего.
  Иначе обновление от SYSTEM оставило бы новые файлы, которым не на чем
  работать, — вместе с обновляльщиком, то есть навсегда.
}
function DesktopRuntimeInstalled(): Boolean;
var
  Found: TFindRec;
begin
  Result := FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\10.*'), Found);
  if Result then
    FindClose(Found);
end;

{
  Видимость загрузки и установки рантайма (с 0.1.74).

  До этого всё шло молча из PrepareToInstall: после «Установить» мастер на
  минуты замирал на странице «Всё готово» — 60 МБ с серверов Microsoft и
  установка рантайма без единого признака жизни. Оператор и администратор
  принимали это за зависание.

  Теперь при обычной установке это делается по нажатию «Установить», до
  подготовки: загрузка — на странице с индикатором (мегабайты, скорость,
  «Прервать»), установка — на своей странице с пояснением, а сам установщик
  Microsoft запущен с /passive и показывает свой ход. Не встало — мастер
  остаётся на странице «Всё готово» с объяснением, на машине не тронуто
  ничего.

  Тихая установка (обновление от SYSTEM) идёт прежним путём из
  PrepareToInstall: смотреть там не на что, а как страница загрузки ведёт
  себя без окна, документация Inno не обещает.
}
const
  RuntimeUrl = 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe';
  RuntimeFile = 'windowsdesktop-runtime-win-x64.exe';

var
  RuntimeDownloadPage: TDownloadWizardPage;
  RuntimeInstallPage: TOutputProgressWizardPage;

procedure InitializeWizard();
begin
  RuntimeDownloadPage := CreateDownloadPage(
    'Загрузка .NET Desktop Runtime 10',
    'EliteSIP работает на платформе .NET от Microsoft. На этом компьютере её ещё нет — скачивается около 60 МБ.',
    nil);
  RuntimeDownloadPage.ShowBaseNameInsteadOfUrl := True;

  RuntimeInstallPage := CreateOutputProgressPage(
    'Установка .NET Desktop Runtime 10',
    'Обычно это одна-три минуты. Ход установки показывает окно Microsoft — закрывать его не нужно.');
end;

{ Ставит скачанный рантайм. Interactive — показывать ли окно установщика Microsoft. }
function RunRuntimeInstaller(Interactive: Boolean): String;
var
  Params: String;
  ShowCmd: Integer;
  ResultCode: Integer;
begin
  Result := '';
  if Interactive then
  begin
    Params := '/install /passive /norestart';
    ShowCmd := SW_SHOW;
  end
  else
  begin
    Params := '/install /quiet /norestart';
    ShowCmd := SW_HIDE;
  end;

  Log('Установка .NET Desktop Runtime 10: ' + Params);
  if not Exec(ExpandConstant('{tmp}\' + RuntimeFile), Params, '', ShowCmd, ewWaitUntilTerminated, ResultCode) then
  begin
    Result := 'Не удалось запустить установщик .NET Desktop Runtime 10: ' + SysErrorMessage(ResultCode);
    Exit;
  end;

  Log(Format('Установщик рантайма завершился с кодом %d', [ResultCode]));

  { 3010 — поставлено, нужна перезагрузка: рантайму она не нужна, чтобы работать. }
  if not DesktopRuntimeInstalled() then
    Result := Format('.NET Desktop Runtime 10 не встал (код %d). Прежняя версия EliteSIP не тронута.', [ResultCode]);
end;

{ Обычная установка: рантайм по нажатию «Установить», с видимым ходом. }
function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  Result := True;
  if (CurPageID <> wpReady) or WizardSilent() or DesktopRuntimeInstalled() then
    Exit;

  Log('.NET Desktop Runtime 10 не найден: загрузка со страницей хода');
  RuntimeDownloadPage.Clear;
  RuntimeDownloadPage.Add(RuntimeUrl, RuntimeFile, '');
  RuntimeDownloadPage.Show;
  try
    try
      RuntimeDownloadPage.Download;
    except
      if RuntimeDownloadPage.AbortedByUser then
        Error := 'Загрузка .NET Desktop Runtime 10 прервана. EliteSIP без неё не запустится.'
      else
        Error := 'Не удалось скачать .NET Desktop Runtime 10: ' + GetExceptionMessage() + #13#10#13#10 +
          'Нужен доступ в интернет к серверам Microsoft (aka.ms, download.visualstudio.microsoft.com).';
      Log(Error);
      MsgBox(Error, mbError, MB_OK);
      Result := False;
      Exit;
    end;
  finally
    RuntimeDownloadPage.Hide;
  end;

  RuntimeInstallPage.Show;
  try
    Error := RunRuntimeInstaller(True);
  finally
    RuntimeInstallPage.Hide;
  end;

  if Error <> '' then
  begin
    Log(Error);
    MsgBox(Error, mbError, MB_OK);
    Result := False;
  end;
end;

{ Тихая установка (и запасной путь): прежняя, молчаливая. }
function InstallDesktopRuntime(): String;
begin
  Result := '';
  if DesktopRuntimeInstalled() then
    Exit;

  Log('.NET Desktop Runtime 10 не найден, ставится без окна');
  try
    DownloadTemporaryFile(RuntimeUrl, RuntimeFile, '', nil);
  except
    Result := 'Не удалось скачать .NET Desktop Runtime 10: ' + GetExceptionMessage();
    Exit;
  end;

  Result := RunRuntimeInstaller(False);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Log('Подготовка: проверка рантайма');
  Result := InstallDesktopRuntime();
  if Result <> '' then
  begin
    Log(Result);
    Exit;
  end;

  if WizardSilent() then
  begin
    Result := 'Установка отложена: не подтверждено, что EliteSIP закрыт.';
    if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -Command "try { if (Get-Process -ErrorAction Stop | Where-Object ProcessName -eq ''EliteSIP.App'') { exit 1 }; exit 0 } catch { exit 2 }"',
      '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then Exit;
    if ResultCode <> 0 then Exit;
    Result := '';
  end;

  AppMovedAside := False;
  if FileExists(AppPath()) then
  begin
    DeleteFile(MovedAsidePath());
    AppMovedAside := RenameFile(AppPath(), MovedAsidePath());
    if AppMovedAside then
      Log('Софтфон переименован на время установки')
    else
      Log('Софтфон переименовать не удалось');
  end;

  Log('Подготовка: снятие софтфона, обновляльщика и прежних установщиков');
  if not WizardSilent() then
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#AppExe}', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#UpdaterExe}', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -Command "Get-Process | Where-Object { ' +
    '$_.ProcessName -like ''{#AppName}-*'' -and $_.ProcessName -notlike ''*{#AppVersion}*'' } | ' +
    'Stop-Process -Force -ErrorAction SilentlyContinue"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  { Процесс уходит не мгновенно: дескрипторы файлов закрываются после него. }
  Sleep(1500);
  Log('Подготовка завершена');
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  { Новый exe на месте — прежний больше не нужен. }
  if (CurStep = ssPostInstall) and AppMovedAside then
    DeleteFile(MovedAsidePath());
end;

procedure DeinitializeSetup();
begin
  { Установка не встала, а новый exe так и не лёг — вернуть прежний, иначе
    оператору нечего будет запустить. }
  if AppMovedAside and FileExists(MovedAsidePath()) then
  begin
    if FileExists(AppPath()) then
      DeleteFile(MovedAsidePath())
    else
      RenameFile(MovedAsidePath(), AppPath());
  end;
end;

{
  Удаление: по желанию — и настройки.

  По умолчанию удаление программы настроек не трогает: переустановка не
  должна стирать рабочее место. Но машину, которую отдают другому человеку
  или выводят из работы, надо уметь очистить целиком — отсюда галочка.

  Настройки, история и журнал лежат в профиле того, кто работал за машиной
  (`%LOCALAPPDATA%\EliteSIP`), а удаляет обычно администратор — у него профиль
  свой. Поэтому чистятся профили всех пользователей машины, плюс общий каталог
  обмена с обновляльщиком.

  Тихое удаление (`/SILENT`, развёртывание через GPO) ничего не спрашивает и
  настройки оставляет: стирать чужие данные без вопроса нельзя.
}
var
  RemoveSettings: Boolean;

function InitializeUninstall(): Boolean;
var
  Form: TSetupForm;
  Note: TNewStaticText;
  Check: TNewCheckBox;
  Confirm, Cancel: TNewButton;
begin
  Result := True;
  RemoveSettings := False;

  if UninstallSilent then
    Exit;

  Form := CreateCustomForm(ScaleX(400), ScaleY(160), False, False);
  try
    Form.Caption := 'Удаление {#AppName}';
    Form.Position := poScreenCenter;

    Note := TNewStaticText.Create(Form);
    Note.Parent := Form;
    Note.Left := ScaleX(16);
    Note.Top := ScaleY(16);
    Note.Width := Form.ClientWidth - ScaleX(32);
    Note.AutoSize := False;
    Note.Height := ScaleY(48);
    Note.WordWrap := True;
    Note.Caption := 'Программа будет удалена с компьютера. Настройки рабочего места, ' +
      'история звонков и журналы по умолчанию сохраняются — на случай переустановки.';

    Check := TNewCheckBox.Create(Form);
    Check.Parent := Form;
    Check.Left := ScaleX(16);
    Check.Top := ScaleY(72);
    Check.Width := Form.ClientWidth - ScaleX(32);
    Check.Height := ScaleY(20);
    Check.Caption := 'Удалить также все настройки, историю звонков и журналы';
    Check.Checked := False;

    Cancel := TNewButton.Create(Form);
    Cancel.Parent := Form;
    Cancel.Width := ScaleX(90);
    Cancel.Height := ScaleY(26);
    Cancel.Left := Form.ClientWidth - ScaleX(16) - Cancel.Width;
    Cancel.Top := Form.ClientHeight - ScaleY(16) - Cancel.Height;
    Cancel.Caption := 'Отмена';
    Cancel.ModalResult := mrCancel;
    Cancel.Cancel := True;

    Confirm := TNewButton.Create(Form);
    Confirm.Parent := Form;
    Confirm.Width := ScaleX(90);
    Confirm.Height := ScaleY(26);
    Confirm.Left := Cancel.Left - ScaleX(8) - Confirm.Width;
    Confirm.Top := Cancel.Top;
    Confirm.Caption := 'Удалить';
    Confirm.ModalResult := mrOk;
    Confirm.Default := True;

    Result := Form.ShowModal() = mrOk;
    RemoveSettings := Check.Checked;
  finally
    Form.Free();
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if (CurUninstallStep <> usPostUninstall) or not RemoveSettings then
    Exit;

  { Общий каталог обмена с обновляльщиком. }
  DelTree(ExpandConstant('{commonappdata}\{#AppName}'), True, True, True);

  { Профили всех пользователей: настройки, история, журнал. }
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -ExecutionPolicy Bypass -Command "Get-ChildItem -LiteralPath (Join-Path $env:SystemDrive ''Users'') ' +
    '-Directory -Force -ErrorAction SilentlyContinue | ForEach-Object { ' +
    'Remove-Item -LiteralPath (Join-Path $_.FullName ''AppData\Local\{#AppName}'') ' +
    '-Recurse -Force -ErrorAction SilentlyContinue }"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;
