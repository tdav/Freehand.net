---
version: alpha
name: Swiss Editorial
description: "Дизайн-система для SaaS-панелей и аналитических экранов в светлой и тёмной теме: карточки на холодном фоне, один синий акцент, крупные цифры."
colors:
  primary: "#0066CC"
  canvas: "#EEF0F4"
  surface: "#FFFFFF"
  surface-raised: "#FFFFFF"
  surface-subtle: "#FAFAFA"
  surface-sunken: "#F2F2F2"
  ink: "#1A1A1A"
  ink-muted: "#5C6370"
  border: "#E0E0E0"
  border-control: "#7D838C"
  neutral-900: "#1A1A1A"
  neutral-500: "#808080"
  neutral-100: "#F2F2F2"
  neutral-50: "#FAFAFA"
  neutral-0: "#FFFFFF"
  primary-100: "#E6F1FB"
  primary-300: "#3388E6"
  primary-500: "#0066CC"
  primary-600: "#0059B8"
  primary-700: "#004488"
  success-100: "#E6F8EA"
  success-300: "#5CD67D"
  success-500: "#28A745"
  success-700: "#1E7E34"
  warning-100: "#FFF4D1"
  warning-300: "#FFD54F"
  warning-500: "#FFC107"
  warning-700: "#CC9A00"
  warning-900: "#5C4300"
  danger-100: "#FDECEE"
  danger-300: "#FF6B75"
  danger-500: "#DC3545"
  danger-700: "#C82333"
  on-primary: "#FFFFFF"
  on-danger: "#FFFFFF"
  on-warning: "#5C4300"
  inverse: "#1A1A1A"
  on-inverse: "#FFFFFF"
  data-blue: "#2758AA"
  data-teal: "#2FA0B0"
  data-coral: "#F28875"
  data-green: "#6FB674"
  data-amber: "#FAC869"
  scrim: "rgba(26, 26, 26, 0.48)"
  dark:
    canvas: "#0F1318"
    surface: "#181D24"
    surface-raised: "#1F252E"
    surface-subtle: "#1C2129"
    surface-sunken: "#262D37"
    ink: "#EEF1F5"
    ink-muted: "#A6B0BD"
    border: "#2E3641"
    border-control: "#7F8A99"
    neutral-500: "#848D99"
    primary-100: "#14304F"
    primary-300: "#3A7CC4"
    primary-500: "#5CA8FF"
    primary-600: "#7BB8FF"
    primary-700: "#9CCAFF"
    success-100: "#12301C"
    success-300: "#2F7D45"
    success-500: "#3FBF5F"
    success-700: "#6FDC8C"
    warning-100: "#38300F"
    warning-900: "#FFDC7A"
    danger-100: "#3D1A1E"
    danger-300: "#B04A54"
    danger-500: "#FF7B84"
    danger-700: "#FFA0A6"
    on-primary: "#06182B"
    on-danger: "#2A0508"
    inverse: "#E6EAF0"
    on-inverse: "#1A1A1A"
    data-blue: "#5B8EE6"
    data-teal: "#3FB4C4"
    scrim: "rgba(0, 0, 0, 0.64)"
typography:
  display:
    fontFamily: Manrope
    fontSize: 64px
    fontWeight: 800
    lineHeight: 72px
    letterSpacing: -0.03em
  h1:
    fontFamily: Manrope
    fontSize: 40px
    fontWeight: 700
    lineHeight: 48px
    letterSpacing: -0.02em
  h2:
    fontFamily: Manrope
    fontSize: 32px
    fontWeight: 700
    lineHeight: 40px
    letterSpacing: -0.02em
  h3:
    fontFamily: Manrope
    fontSize: 20px
    fontWeight: 600
    lineHeight: 28px
    letterSpacing: -0.01em
  body:
    fontFamily: Manrope
    fontSize: 16px
    fontWeight: 400
    lineHeight: 24px
  body-sm:
    fontFamily: Manrope
    fontSize: 14px
    fontWeight: 400
    lineHeight: 20px
  label:
    fontFamily: Manrope
    fontSize: 14px
    fontWeight: 600
    lineHeight: 20px
  caption:
    fontFamily: Manrope
    fontSize: 12px
    fontWeight: 400
    lineHeight: 18px
  overline:
    fontFamily: Manrope
    fontSize: 12px
    fontWeight: 700
    lineHeight: 16px
    letterSpacing: 0.06em
  metric:
    fontFamily: Manrope
    fontSize: 36px
    fontWeight: 600
    lineHeight: 40px
    letterSpacing: -0.02em
  metric-sm:
    fontFamily: Manrope
    fontSize: 24px
    fontWeight: 600
    lineHeight: 32px
    letterSpacing: -0.01em
rounded:
  none: 0px
  sm: 4px
  md: 8px
  lg: 12px
  full: 999px
spacing:
  space-1: 4px
  space-2: 8px
  space-3: 12px
  space-4: 16px
  space-6: 24px
  space-8: 32px
  control-sm: 32px
  control-md: 40px
  control-lg: 48px
  nav-width: 256px
  nav-rail: 76px
  nav-item: 44px
  nav-icon: 26px
  nav-badge: 20px
  bar-height: 72px
  border-width-1: 1px
  border-width-2: 2px
elevation:
  elevation-1: "0 1px 3px rgba(16, 24, 40, 0.08)"
  elevation-2: "0 6px 16px rgba(16, 24, 40, 0.10)"
  elevation-3: "0 16px 40px rgba(16, 24, 40, 0.18)"
  glow-primary: "0 4px 12px rgba(0, 102, 204, 0.28)"
  glow-danger: "0 4px 12px rgba(220, 53, 69, 0.28)"
  focus-ring: "0 0 0 2px #ffffff, 0 0 0 4px #0066cc"
  dark:
    elevation-1: "0 1px 3px rgba(0, 0, 0, 0.40)"
    elevation-2: "0 6px 16px rgba(0, 0, 0, 0.45)"
    elevation-3: "0 16px 40px rgba(0, 0, 0, 0.60)"
    glow-primary: "0 4px 12px rgba(92, 168, 255, 0.18)"
    glow-danger: "0 4px 12px rgba(255, 123, 132, 0.18)"
    focus-ring: "0 0 0 2px #181d24, 0 0 0 4px #5ca8ff"
motion:
  state-change:
    duration: 150ms
    timingFunction: ease
  progress-fill:
    duration: 300ms
    timingFunction: ease
  spinner-turn:
    duration: 800ms
    timingFunction: linear
  skeleton-shimmer:
    duration: 1400ms
    timingFunction: ease
components:
  button-primary:
    backgroundColor: "{colors.primary-500}"
    textColor: "{colors.on-primary}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    height: 40px
    padding: 0 16px
  button-primary-hover:
    backgroundColor: "{colors.primary-600}"
    textColor: "{colors.on-primary}"
  button-primary-active:
    backgroundColor: "{colors.primary-700}"
    textColor: "{colors.on-primary}"
  button-secondary:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.primary-500}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    height: 40px
    padding: 0 16px
  button-secondary-hover:
    backgroundColor: "{colors.primary-100}"
    textColor: "{colors.primary-500}"
  button-ghost:
    textColor: "{colors.primary-500}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    height: 40px
    padding: 0 16px
  button-ghost-hover:
    backgroundColor: "{colors.primary-100}"
    textColor: "{colors.primary-500}"
  button-danger:
    backgroundColor: "{colors.danger-500}"
    textColor: "{colors.on-danger}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    height: 40px
    padding: 0 16px
  button-danger-hover:
    backgroundColor: "{colors.danger-700}"
    textColor: "{colors.on-danger}"
  button-warning:
    backgroundColor: "{colors.warning-500}"
    textColor: "{colors.on-warning}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    height: 40px
    padding: 0 16px
  button-disabled:
    backgroundColor: "{colors.surface-sunken}"
    textColor: "{colors.neutral-500}"
  icon-button:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    rounded: "{rounded.md}"
    size: 40px
  input:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    typography: "{typography.body-sm}"
    rounded: "{rounded.md}"
    height: 40px
    padding: 0 12px
  input-disabled:
    backgroundColor: "{colors.surface-sunken}"
    textColor: "{colors.neutral-500}"
  checkbox:
    backgroundColor: "{colors.surface}"
    rounded: "{rounded.sm}"
    size: 18px
  checkbox-checked:
    backgroundColor: "{colors.primary-500}"
    textColor: "{colors.on-primary}"
  switch:
    backgroundColor: "{colors.border-control}"
    rounded: "{rounded.full}"
    width: 36px
    height: 20px
  switch-on:
    backgroundColor: "{colors.primary-500}"
  tab:
    textColor: "{colors.ink-muted}"
    typography: "{typography.label}"
    padding: 12px 0
  tab-selected:
    textColor: "{colors.primary-500}"
  page-button:
    textColor: "{colors.ink}"
    typography: "{typography.label}"
    rounded: "{rounded.md}"
    size: 32px
  page-button-current:
    backgroundColor: "{colors.primary-500}"
    textColor: "{colors.on-primary}"
  card:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    rounded: "{rounded.lg}"
    padding: 24px
  stat-card:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    typography: "{typography.metric}"
    rounded: "{rounded.lg}"
    padding: 16px 24px
  list-item:
    textColor: "{colors.ink}"
    typography: "{typography.body-sm}"
    padding: 12px 24px
  badge:
    backgroundColor: "{colors.surface-sunken}"
    textColor: "{colors.ink}"
    rounded: "{rounded.full}"
    height: 24px
    padding: 0 8px
  badge-info:
    backgroundColor: "{colors.primary-100}"
    textColor: "{colors.primary-700}"
  badge-success:
    backgroundColor: "{colors.success-100}"
    textColor: "{colors.success-700}"
  badge-warning:
    backgroundColor: "{colors.warning-100}"
    textColor: "{colors.warning-900}"
  badge-danger:
    backgroundColor: "{colors.danger-100}"
    textColor: "{colors.danger-700}"
  avatar:
    backgroundColor: "{colors.primary-500}"
    textColor: "{colors.on-primary}"
    rounded: "{rounded.full}"
    size: 40px
  tooltip:
    backgroundColor: "{colors.inverse}"
    textColor: "{colors.on-inverse}"
    typography: "{typography.caption}"
    rounded: "{rounded.sm}"
    padding: 6px 10px
  progress-track:
    backgroundColor: "{colors.surface-sunken}"
    rounded: "{rounded.full}"
    height: 8px
  progress-bar:
    backgroundColor: "{colors.data-blue}"
    rounded: "{rounded.full}"
  toast:
    backgroundColor: "{colors.surface-raised}"
    textColor: "{colors.ink}"
    typography: "{typography.body-sm}"
    rounded: "{rounded.md}"
    padding: 12px 16px
    width: 340px
  toast-success:
    backgroundColor: "{colors.success-100}"
    textColor: "{colors.ink}"
  alert-warning:
    backgroundColor: "{colors.warning-100}"
    textColor: "{colors.ink}"
    rounded: "{rounded.md}"
    padding: 12px 16px
  modal:
    backgroundColor: "{colors.surface-raised}"
    textColor: "{colors.ink}"
    rounded: "{rounded.lg}"
    padding: 24px
    width: 400px
  skeleton:
    backgroundColor: "{colors.surface-sunken}"
    rounded: "{rounded.sm}"
    height: 12px
  empty-state-icon:
    backgroundColor: "{colors.primary-100}"
    textColor: "{colors.primary-500}"
    rounded: "{rounded.lg}"
    size: 56px
  sidebar:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    width: 256px
  sidebar-rail:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    width: 76px
  sidebar-item:
    textColor: "{colors.ink}"
    rounded: "{rounded.md}"
    height: 44px
    padding: 0 12px 0 9px
  sidebar-item-current:
    backgroundColor: "{colors.primary-100}"
    textColor: "{colors.primary-700}"
  sidebar-badge:
    backgroundColor: "{colors.primary-100}"
    textColor: "{colors.primary-700}"
    rounded: "{rounded.full}"
    height: 20px
  top-bar:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.ink}"
    height: 72px
    padding: 0 24px
  account-menu:
    backgroundColor: "{colors.surface-raised}"
    textColor: "{colors.ink}"
    rounded: "{rounded.lg}"
    width: 256px
---

# Swiss Editorial

## Overview

Система для SaaS-панелей и аналитических экранов. Характер строгий и спокойный: швейцарская сетка, много воздуха, один синий акцент и крупные цифры. Две темы: светлая (основная) и тёмная.

- Экран собирается из карточек `surface` на фоне `canvas`. В светлой теме карточка белая, а фон серый; в тёмной карточка светлее фона.
- Акцент один: `primary-500`. Он отмечает главное действие, выбранное состояние и ссылки. Заголовки и декоративные плашки им не красят.
- Иерархию задают размер и насыщенность шрифта. Цвет несёт смысл: статус, выбор, ряд данных.
- На одном экране одна основная кнопка. Остальные действия контурные и текстовые.

## Colors

Значения светлой темы лежат в `colors` во вступительном блоке, тёмной — в `colors.dark`; чего там нет, совпадает со светлой. Ключ `primary` повторяет `primary-500`.

| Роль | Токены | Правило |
| --- | --- | --- |
| Фон и поверхности | `canvas`, `surface`, `surface-subtle`, `surface-sunken` | `canvas` под карточками; `surface` для карточек, полей, окон; `surface-subtle` для чётных строк; `surface-sunken` для отключённых элементов и дорожек |
| Текст | `ink`, `ink-muted` | `ink` для основного текста, `ink-muted` для подписей, плейсхолдеров и иконок |
| Границы | `border`, `border-control` | `border` для карточек и разделителей; `border-control` для контуров полей, флажков и выключенного переключателя |
| Акцент | `primary-100` … `primary-700` | 500 в покое, 600 под курсором, 700 при нажатии, 100 как подложка, 300 как обводка |
| Статусы | `success-*`, `warning-*`, `danger-*` | Шаг 100 — подложка, 300 и 500 — заливки и обводки, 700 (у warning 900) — текст |
| Данные | `data-blue`, `data-teal`, `data-coral`, `data-green`, `data-amber` | Ряды графиков именно в этом порядке, не больше пяти на графике |
| Затемнение | `scrim` | Только под модальным окном |

- `neutral-500` не годится для текста: только отключённые элементы и неактивные индикаторы.
- На `primary-500` и `danger-500` текст только `on-primary` и `on-danger`. На `warning-500` и `warning-300` текст `on-warning`. Тултип — `inverse` с текстом `on-inverse`, всплывающее — `surface-raised`.
- Текст статуса: `success-700`, `danger-700`, `warning-900`, `primary-700` на своих подложках `-100`. Шаги 300 и 500 как текст на белом не используются.
- Статус всегда пишется словом и цветом вместе. Рост и падение сопровождаются стрелкой и знаком числа.
- `data-coral`, `data-green` и `data-amber` светлые: ими рисуют столбцы, полосы и секторы, но не тонкие линии и не текст. Каждому ряду нужна подпись.
- Контраст текста на его фоне не ниже 4,5:1, контуров и значимых иконок не ниже 3:1.

### Темы

- Тему включает атрибут `data-theme="light"` или `data-theme="dark"` на `<html>`. Компоненты менять не нужно: они берут цвета только из токенов.
- Не пишите цвета числом и не ссылайтесь на `neutral-*` напрямую: они не меняются с темой, кроме `neutral-500`. Берите роли: `surface`, `ink`, `border`, `inverse`.
- В тёмной теме акценты светлее, поэтому текст на них тёмный. Он уже заложен в `on-primary` и `on-danger`; не подставляйте белый.
- Глубину в тёмной теме показывает светлота поверхности: `canvas` → `surface` → `surface-raised`. Тени лишь дополняют её.
- Шаг `-100` в тёмной теме — тёмная подложка, `-700` (у warning `-900`) — светлый текст на ней. Роли шагов те же, что в светлой.
- По умолчанию следуйте теме устройства и дайте человеку выбор: светлая, тёмная, как в системе.

## Typography

Одна гарнитура: Manrope (Google Fonts), начертания 400, 500, 600, 700, 800. Запасной стек: `system-ui, -apple-system, "Segoe UI", sans-serif`.

| Стиль | Размер / интерлиньяж | Вес | Где |
| --- | --- | --- | --- |
| `display` | 64 / 72 | 800 | Обложки и пустые экраны, один раз на странице |
| `h1` | 40 / 48 | 700 | Заголовок страницы |
| `h2` | 32 / 40 | 700 | Заголовок раздела |
| `h3` | 20 / 28 | 600 | Заголовок карточки и модального окна |
| `body` | 16 / 24 | 400 | Длинный текст и описания |
| `body-sm` | 14 / 20 | 400 | Текст интерфейса: поля, строки списков, тосты |
| `label` | 14 / 20 | 600 | Подписи кнопок, полей, вкладок |
| `caption` | 12 / 18 | 400 | Пояснения, подписи осей |
| `overline` | 12 / 16 | 700 | Прописные рубрики над группами |
| `metric` | 36 / 40 | 600 | Главное число карточки показателя |
| `metric-sm` | 24 / 32 | 600 | Второстепенные числа, значение в кольце |

- Цифрам в столбцах и карточках включается `font-variant-numeric: tabular-nums`.
- `overline` набирается прописными и не заменяет заголовок карточки.

## Layout

- Отступы только из шкалы: `space-1` 4, `space-2` 8, `space-3` 12, `space-4` 16, `space-6` 24, `space-8` 32 px.
- Поля карточки `space-6`. Шапка карточки `space-4` по вертикали и `space-6` по горизонтали.
- Между карточками показателей `space-4`, между разделами `space-6`. Внутри группы элементов `space-2` или `space-3`, между подписью и полем `space-1`.
- Страница — AppShell: 8 колонок, промежуток `space-4`, поля `space-6`, макет 1440 × 1024. Показатели по 2 колонки, графики и списки 4 + 4 или 5 + 3. На телефоне всё складывается в одну колонку.
- Высота элементов управления: `control-sm` 32, `control-md` 40 (по умолчанию), `control-lg` 48 px.

### Навигация

- Основное меню — Sidebar слева, во всю высоту окна. Три режима: раскрытое `nav-width` 256 от 1200px, свёрнутое `nav-rail` 76 на 768–1199px, выезжающая панель 256 до 767px.
- Ритм меню: поле `space-4`, пункт `nav-item` 44, иконка `nav-icon` 26, слева от неё 9 (половина разницы 44 и 26), до подписи `space-3`, между пунктами `space-1`, между разделами `space-6`.
- Иконки стоят на одной оси, 38px от края, и в раскрытом, и в свёрнутом меню. Не меняйте поля по отдельности: ось сдвинется.
- Шапка меню, верхняя панель и блок аккаунта одной высоты, `bar-height` 72, линии под ними совпадают.
- Кнопка сворачивания стоит в верхней панели слева и на телефоне открывает ту же панель.
- Текущая страница — подложка `primary-100` и текст `primary-700`, без цветной полосы сбоку.
- Личное (профиль, тема, выход) живёт в AccountMenu внизу меню, а не среди страниц.

## Elevation & Depth

Тени лежат в ключе `elevation` вступительного блока.

- `elevation-1` — карточки в покое. `elevation-2` — карточка под курсором, тултипы, выпадающие списки. `elevation-3` — тосты и модальные окна.
- `glow-primary` и `glow-danger` — мягкое цветное свечение только под залитыми кнопками.
- `focus-ring` — видимый фокус с клавиатуры: зазор 2 px цвета поверхности и сплошное кольцо `primary-500` 2 px. У полей ввода вместо него граница `primary-500` и ореол `primary-100`.
- Глубину показывают тень и граница вместе: у карточки всегда есть граница `border-width-1` цветом `border`.

## Shapes

- `rounded.md` (8 px) — кнопки, поля, тосты, баннеры. `rounded.lg` (12 px) — карточки и модальные окна. `rounded.sm` (4 px) — флажки, тултипы, мелкие плашки. `rounded.full` — бейджи, переключатель, полосы прогресса, аватары. `rounded.none` — таблицы и элементы, прижатые к краю.
- Граница по умолчанию `border-width-1`. `border-width-2` цветом `primary-500` — только выбранная вкладка и контур фокуса.
- Пунктирная граница отмечает зону загрузки файлов и больше ничего.
- Иконки контурные, 24×24, линия 2 px со скруглёнными концами, цвет `currentColor`. В кнопках и полях 16 px, в тостах и баннерах 20 px, в боковом меню 26 px, в пустых состояниях 28 px. Собственного набора иконок в системе нет.

## Motion & Micro-interaction

- Смена цвета, границы и тени длится `state-change` (150 ms). Других анимаций у элементов управления нет.
- Наведение сдвигает заливку на шаг в сторону большего контраста с подписью: `primary-500` → `primary-600`, `danger-500` → `danger-700`, `warning-500` → `warning-300`. Контурные и текстовые кнопки получают подложку `primary-100`.
- Отключённый элемент: заливка `surface-sunken`, граница `border`, текст `neutral-500`, без тени и без реакции на курсор.
- Загрузка: спиннер внутри кнопки, подпись остаётся («Сохраняем…»).
- При системной настройке уменьшения движения спиннер и блик скелетона останавливаются.

## Voice & Content Strategy

- Обращение на «вы», без восклицательных знаков и эмодзи.
- Заголовки и кнопки пишутся с прописной буквы только в начале: «Сохранить изменения».
- Кнопка называет действие глаголом: «Создать проект», «Удалить», «Отмена».
- Ошибка говорит, что не так и как исправить: «Неверный формат почты. Пример: name@company.uz».
- Числа пишутся с разделителем разрядов и единицей: «48 921 $», «5,2 %». Изменение — со стрелкой: «▲ 12 %».

## Components

Компоненты реализованы CSS-классами с префиксом `se-` в файле `components/bundle.css` дизайн-системы; скрипты и React не нужны. Ключ `components` вступительного блока описывает их основные значения.

| Группа | Компонент | Классы | Назначение |
| --- | --- | --- | --- |
| Действия | Button | `se-btn` + `--primary`, `--secondary`, `--ghost`, `--danger`, `--warning`, `--sm`, `--lg` | Запускает действие |
| Действия | IconButton | `se-btn se-btn--icon` | Квадратная кнопка с одной иконкой, обязателен `aria-label` |
| Ввод | TextField | `se-field`, `se-label`, `se-input`, `se-help`, `se-field--error` | Поле с подписью и пояснением |
| Ввод | Select | `se-select`, `se-select--sm` | Выбор одного из пяти и более вариантов |
| Ввод | Checkbox | `se-check` | Независимый выбор |
| Ввод | Radio | `se-check` с `type="radio"` | Один из двух–четырёх вариантов |
| Ввод | Switch | `se-switch` | Мгновенное включение настройки |
| Навигация | Tabs | `se-tabs`, `se-tab` | Равноправные разделы одного экрана |
| Навигация | Breadcrumbs | `se-breadcrumbs` | Путь до текущей страницы |
| Навигация | Pagination | `se-pagination`, `se-page` | Страницы длинного списка |
| Навигация | Sidebar | `se-nav`, `se-nav--rail`, `se-nav__item`, `se-nav__badge` | Основное меню: раскрытое, свёрнутое, выезжающее |
| Навигация | AccountMenu | `se-menu` | Личные действия и выход |
| Навигация | AppShell | `se-app`, `se-topbar`, `se-content`, `se-grid`, `se-col-2`…`se-col-6` | Каркас страницы с сеткой |
| Данные | Card | `se-card`, `__header`, `__title`, `__body`, `__footer` | Белая поверхность для связанного содержимого |
| Данные | StatCard | `se-stat`, `se-trend--up`, `se-trend--down` | Одно ключевое число и его изменение |
| Данные | ListItem | `se-list`, `se-list__item`, `se-dot` | Строка с маркером, названием и значением |
| Данные | Badge | `se-badge` + `--info`, `--success`, `--warning`, `--danger`, `--dot` | Одно-два слова статуса |
| Данные | Avatar | `se-avatar`, `se-avatar__status` | Человек: фото, инициалы или силуэт |
| Данные | Tooltip | `se-tooltip`, атрибут `data-se-tooltip` | Короткое пояснение по наведению и фокусу |
| Данные | Progress | `se-progress`, `se-progress__bar` | Доля от целого полосой |
| Данные | Meter | `se-meter` | Одна доля от ста процентов кольцом |
| Обратная связь | Toast | `se-toast` + тон | Сообщение о результате, исчезает само |
| Обратная связь | AlertBanner | `se-alert` + тон | Постоянное сообщение внутри страницы |
| Обратная связь | Modal | `se-scrim`, `se-modal` | Подтверждение необратимого действия |
| Обратная связь | Spinner | `se-spinner` | Ожидание неизвестной длительности |
| Обратная связь | Skeleton | `se-skeleton` | Заглушка формы будущего содержимого |
| Обратная связь | EmptyState | `se-empty` | Почему данных нет и какой первый шаг |

## Do's and Don'ts

- Кладите карточки на `canvas`; не кладите карточку на фон её же цвета и не вкладывайте карточки глубже одного уровня.
- Оставляйте на экране одну основную кнопку; не ставьте две рядом и не красьте кнопки вручную.
- Берите отступы и радиусы только из шкал; не вводите промежуточные значения.
- Пишите статус словом и цветом; не полагайтесь на один цвет, особенно для роста и падения.
- Сохраняйте видимый фокус; не убирайте его без замены.
- Используйте `ink-muted` для вторичного текста; не используйте для текста `neutral-500` и шаги 300 и 500 статусных цветов.
- Подписывайте каждый ряд графика; не показывайте больше пяти рядов.
- Не используйте эмодзи, цветные пиктограммы, градиенты и тени вне токенов `elevation`.
