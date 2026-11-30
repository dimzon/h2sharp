# Selective JVM oracle

## Зачем

Канонический исходный эталон порта остаётся `reference/H2_COMMIT.txt` =
`27c51709fef687bc064f23c8dd495b566c69bb93`. Отдельный upstream-оракул
`reference/H2_UPSTREAM_AUDIT_COMMIT.txt` = `1a1ca49da6ee10ed0502da0eeba0a18649f0e13e`
показывает, как H2 выглядит после всех исправлений.

Порт взял из этого диапазона не все коммиты, а выбранное подмножество. Поэтому для
исполняемой дифференциальной проверки используется третий оракул: пин + ровно те
upstream-коммиты, которые перенесены в код. Это не revision upstream и не замена
`H2_COMMIT.txt`; это воспроизводимый jar для проверки выбранного контракта.

Pin оракула: `reference/H2_SELECTIVE_ORACLE_COMMIT.txt` =
`956215ebc0f5edd2e6dabb24c905ae4480177cc4` — это хэш **дерева** финального
состояния, не коммита: cherry-pick ставит текущую committer-date, поэтому хэш
коммита меняется между сборками, а дерево — единственная стабильная
идентичность (файл называется COMMIT исторически).

## Как собрать

Из корня репозитория:

```bash
bash tools/oracle/build-selective-oracle.sh artifacts/reference-selective
cd artifacts/reference-selective/h2
mvn -B -q -DskipTests package
```

Второй аргумент скрипта — необязательный источник клона; по умолчанию это
`https://github.com/h2database/h2database.git`. Локально можно использовать уже
имеющийся checkout:

```bash
bash tools/oracle/build-selective-oracle.sh artifacts/reference-selective \
  C:/Work/h2sharp/reference/h2
```

Скрипт:

1. клонирует H2;
2. проверяет базовый коммит `27c51709`;
3. применяет 18 выбранных коммитов в том же порядке, в котором они идут в upstream;
4. разрешает известные конфликты в пользу финальной формы upstream;
5. проверяет, что дерево HEAD равно pin из `reference/H2_SELECTIVE_ORACLE_COMMIT.txt`.

Включены: `f345881e`, `fd3b1921`, `c02e1ec9`, `919de70d4`, `c1c67c62`,
`1ee3a2ad`, `70831ecb`, `d2f7ca35`, `e7e7a3ffd`, `b765a65b1`, `2f377531`,
`df0c4ea8`, `ea19aa42`, `1729a22e3`, `43ba48fa`, `e9bfa13ed`, `bd2b0219`,
`aec6cf00`, `5fbf047a`.

Не включены: `b9eebed9` (incomplete chunk metadata), `2ddc82f9` (GROUP BY
FROM-column before alias). Половина `dc10eaf0` (CASE typed NULL) перенесена в
порт отдельно и закреплена `CaseTypedNullTests`; её изменения ожиданий
защищённых скриптов (`predicates/in.sql`) живут в скипе prefix-прогона до
бампа pin.

## Как гонять

Локальный полный прогон поверх selective-оракула:

```bash
export H2SHARP_REQUIRE_ORACLE=1
export H2SHARP_REFERENCE_ROOT=artifacts/reference-selective
dotnet test tests/H2Sharp.Tests/H2Sharp.Tests.csproj \
  --settings artifacts/upstream-port/sequential.runsettings -m:1 \
  --filter "Category!=BlockedByPort"
```

Тесты с `UpstreamJavaOracleFact` требуют checkout `1a1ca49` и под этим корнем
пропускаются: они живут в отдельном upstream-conformance job. Тесты с
`SelectiveJavaOracleFact` и обычные `JavaOracleFact` работают против selective-jar.

В CI то же самое делает job `selective-conformance`; он собирает oracle скриптом,
строит jar и гоняет `--filter "SelectiveOracle=true&Category!=BlockedByPort"`
с `H2SHARP_REQUIRE_ORACLE=1`.

## Ограничение

Selective-оракул проверяет только выбранное подмножество. Он не доказывает
соответствие ни `27c51709`, ни `1a1ca49` целиком: для этого остались два
независимых conformance job. Любой новый портированный коммит должен быть
добавлен в `tools/oracle/build-selective-oracle.sh`, а pin — пересобран и
обновлён в тот же момент.
