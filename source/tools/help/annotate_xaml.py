"""
Adds help anchors, contextual «?» icons and learning hints to the ExileCore XAML views.

The mapping below is the single list of where help is attached. Run once; running again is a no-op because every
edit checks whether it is already present. Usage: python annotate_xaml.py <src/ExileCore.App> [--check]

Edit kinds
  name     x:Name="X"            -> add help:Help.Anchor="ID" to that element
  content  Content="X" (n-th)    -> add an anchor to that element
  header   Header="X"            -> add an anchor to that expander
  uid      Uid="X"               -> add an anchor to that navigation item
  label    <TextBlock Text="X"/> -> <help:LabelWithHelp Text="X" Topic="ID"/>: the caption with its «?» (static labels only)
  after    element with Content="X" or x:Name="X" -> insert a «?» right after it (horizontal panels)
  hint     <TextBlock Text^="X"> -> insert <help:LearningHint Topic="ID"/> before that label (vertical panels)
"""
import re
import sys
import pathlib

HELP_NS = 'xmlns:help="clr-namespace:ExileCore.App.Help"'

# (file, kind, match, id, extra)
MAP = [
    # ---- Main window: navigation, price check, whispers, market, settings ----
    *[('MainWindow.xaml', 'uid', uid, 'Nav.' + uid, None) for uid in
      ['overview', 'equipment', 'skills', 'passives', 'configuration', 'calcs', 'trade', 'optimization', 'craft', 'advisor',
       'builds', 'settings', 'updates']],
    ('MainWindow.xaml', 'name', 'CollapseButton', 'App.Collapse', None),
    ('MainWindow.xaml', 'name', 'FocusTreeButton', 'PassiveTree.Focus', None),
    ('MainWindow.xaml', 'name', 'RuntimeStatusText', 'App.Runtime', None),
    ('MainWindow.xaml', 'name', 'CalculationStatusText', 'App.CalculationStatus', None),
    ('MainWindow.xaml', 'name', 'CheckPriceButton', 'Price.Check', None),
    ('MainWindow.xaml', 'content', 'Из буфера', 'Price.FromClipboard', 1),
    ('MainWindow.xaml', 'name', 'MedianPriceText', 'Price.Estimate', None),
    ('MainWindow.xaml', 'name', 'PriceListingsList', 'Price.Listings', None),
    ('MainWindow.xaml', 'name', 'OpenTradeButton', 'Price.OpenTrade', None),
    ('MainWindow.xaml', 'name', 'ModsList', 'Price.Mods', None),
    ('MainWindow.xaml', 'label', 'Рыночная оценка', 'Price.Estimate', None),
    ('MainWindow.xaml', 'label', 'Предложения', 'Price.Listings', None),
    ('MainWindow.xaml', 'name', 'WatchLogToggle', 'Whispers.Watch', None),
    ('MainWindow.xaml', 'name', 'WhispersList', 'Whispers.List', None),
    ('MainWindow.xaml', 'name', 'InviteLastButton', 'Whispers.LastBuyer', None),
    ('MainWindow.xaml', 'content', 'Выбрать файл', 'Whispers.LogFile', 1),
    ('MainWindow.xaml', 'label', 'Входящие', 'Whispers.Inbox', None),
    ('MainWindow.xaml', 'label', 'Последний покупатель', 'Whispers.LastBuyer', None),
    ('MainWindow.xaml', 'label', 'Client.txt', 'Whispers.LogFile', None),
    ('MainWindow.xaml', 'name', 'MarketTypePicker', 'Market.Type', None),
    ('MainWindow.xaml', 'name', 'MarketLeaguePicker', 'Market.League', None),
    ('MainWindow.xaml', 'name', 'MarketMaxBox', 'Market.Max', None),
    ('MainWindow.xaml', 'name', 'MarketRareOnly', 'Market.RareOnly', None),
    ('MainWindow.xaml', 'content', 'Найти', 'Market.Find', 1),
    ('MainWindow.xaml', 'name', 'MarketListingsList', 'Market.Results', None),
    ('MainWindow.xaml', 'name', 'CurrencyList', 'Market.Rates', None),
    ('MainWindow.xaml', 'label', 'Базовый тип', 'Market.Type', None),
    ('MainWindow.xaml', 'label', 'Макс. Divine', 'Market.Max', None),
    ('MainWindow.xaml', 'label', 'Курсы валют', 'Market.Rates', None),
    ('MainWindow.xaml', 'name', 'SettingsLeaguePicker', 'Settings.League', None),
    ('MainWindow.xaml', 'name', 'OpacitySlider', 'Settings.Overlay', None),
    ('MainWindow.xaml', 'name', 'AutoHideBox', 'Settings.AutoHide', None),
    ('MainWindow.xaml', 'name', 'LogPathBox', 'Settings.LogPath', None),
    ('MainWindow.xaml', 'name', 'PriceHotkeyButton', 'Settings.Hotkeys', None),
    ('MainWindow.xaml', 'name', 'DiagnosticModeCheck', 'Settings.DiagnosticMode', None),
    ('MainWindow.xaml', 'content', 'Сохранить настройки', 'Settings.Save', 1),
    ('MainWindow.xaml', 'content', 'Очистить кэш', 'Settings.Cache', 1),
    ('MainWindow.xaml', 'label', 'Лига и торговля', 'Settings.League', None),
    ('MainWindow.xaml', 'label', 'Оверлей', 'Settings.Overlay', None),
    ('MainWindow.xaml', 'label', 'Скрыть через, сек', 'Settings.AutoHide', None),
    ('MainWindow.xaml', 'label', 'Path of Exile 2', 'Settings.LogPath', None),
    ('MainWindow.xaml', 'label', 'Горячие клавиши', 'Settings.Hotkeys', None),
    ('MainWindow.xaml', 'label', 'Хранилище и диагностика', 'Settings.Storage', None),

    # ---- Build workspace: header, overview, skills, configuration, import, library ----
    ('Hub/HubBuildView.xaml', 'name', 'BuildPicker', 'Build.Picker', None),
    ('Hub/HubBuildView.xaml', 'content', '+ Новый', 'Build.New', 1),
    ('Hub/HubBuildView.xaml', 'content', 'Сохранить', 'Build.Save', 1),
    ('Hub/HubBuildView.xaml', 'content', 'Удалить', 'Build.Delete', 1),
    ('Hub/HubBuildView.xaml', 'after', 'Сохранить', 'Build.Header', 1),
    ('Hub/HubBuildView.xaml', 'name', 'MetricCards', 'Overview.Metrics', None),
    ('Hub/HubBuildView.xaml', 'name', 'ResistanceCards', 'Overview.Resistances', None),
    ('Hub/HubBuildView.xaml', 'name', 'StrengthText', 'Overview.Attributes', None),
    ('Hub/HubBuildView.xaml', 'name', 'Warnings', 'Overview.Warnings', None),
    ('Hub/HubBuildView.xaml', 'name', 'OverviewStatus', 'Overview.Status', None),
    ('Hub/HubBuildView.xaml', 'name', 'BuildStats', 'Overview.Stats', None),
    ('Hub/HubBuildView.xaml', 'name', 'OffenceSelection', 'Overview.MainSkill', None),
    ('Hub/HubBuildView.xaml', 'name', 'BuildNameBox', 'Overview.Character', None),
    ('Hub/HubBuildView.xaml', 'name', 'ClassPicker', 'Overview.Class', None),
    ('Hub/HubBuildView.xaml', 'name', 'LevelBox', 'Overview.Level', None),
    ('Hub/HubBuildView.xaml', 'label', 'Сопротивления', 'Overview.Resistances', None),
    ('Hub/HubBuildView.xaml', 'label', 'Сила', 'Overview.Attributes', None),
    ('Hub/HubBuildView.xaml', 'label', 'Защита и ресурсы', 'Overview.Stats', None),
    ('Hub/HubBuildView.xaml', 'label', 'Персонаж', 'Overview.Character', None),
    ('Hub/HubBuildView.xaml', 'label', 'Восхождение', 'Overview.Class', None),
    ('Hub/HubBuildView.xaml', 'name', 'GearPanel', 'Equipment.View', None),
    ('Hub/HubBuildView.xaml', 'content', 'Добавить группу', 'Skills.AddGroup', 1),
    ('Hub/HubBuildView.xaml', 'name', 'SkillList', 'Skills.List', None),
    ('Hub/HubBuildView.xaml', 'label', 'Группы умений', 'Skills.Groups', 2),
    ('Hub/HubBuildView.xaml', 'label', 'Камни', 'Skills.Gems', None),
    ('Hub/HubBuildView.xaml', 'name', 'TreeView', 'PassiveTree.View', None),
    ('Hub/HubBuildView.xaml', 'name', 'ConfigSearch', 'Config.Search', None),
    ('Hub/HubBuildView.xaml', 'name', 'ConfigEditor', 'Config.Editor', None),
    ('Hub/HubBuildView.xaml', 'label', 'Условия боя PoB2', 'Config.Section', None),
    ('Hub/HubBuildView.xaml', 'hint', 'Список, типы и подписи', 'Config.Hint', None),
    ('Hub/HubBuildView.xaml', 'name', 'PobBox', 'Import.Box', None),
    ('Hub/HubBuildView.xaml', 'content', 'Импортировать', 'Import.Import', 1),
    ('Hub/HubBuildView.xaml', 'content', 'Экспортировать XML', 'Import.Export', 1),
    ('Hub/HubBuildView.xaml', 'name', 'PobStatus', 'Import.Status', None),
    ('Hub/HubBuildView.xaml', 'label', 'Импорт и экспорт PoB2', 'Import.Code', None),
    ('Hub/HubBuildView.xaml', 'hint', 'Вставьте код Path of Building 2', 'Import.Hint', None),
    ('Hub/HubBuildView.xaml', 'name', 'LibrarySearch', 'Library.Search', None),
    ('Hub/HubBuildView.xaml', 'name', 'LibraryList', 'Library.List', None),
    ('Hub/HubBuildView.xaml', 'name', 'LibraryOpen', 'Library.Open', None),
    ('Hub/HubBuildView.xaml', 'name', 'LibraryDuplicate', 'Library.Duplicate', None),
    ('Hub/HubBuildView.xaml', 'name', 'LibraryDelete', 'Library.Delete', None),
    ('Hub/HubBuildView.xaml', 'content', 'Новый билд', 'Library.New', 1),
    ('Hub/HubBuildView.xaml', 'content', 'Импорт или экспорт PoB2', 'Library.Import', 1),
    ('Hub/HubBuildView.xaml', 'label', 'Сохранённые билды', 'Library.List', None),
    ('Hub/HubBuildView.xaml', 'label', 'Действия', 'Library.Actions', None),
    ('Hub/HubBuildView.xaml', 'label', 'Как хранятся билды', 'Library.Storage', None),

    # ---- Equipment ----
    ('Hub/EquipmentView.xaml', 'name', 'Board', 'Equipment.Slots', None),
    ('Hub/EquipmentView.xaml', 'name', 'DetailPanel', 'Equipment.Details', None),
    ('Hub/EquipmentView.xaml', 'name', 'DetailPaste', 'Equipment.Paste', None),
    ('Hub/EquipmentView.xaml', 'content', 'Сравнить', 'Equipment.Compare', 1),
    ('Hub/EquipmentView.xaml', 'name', 'DetailCopy', 'Equipment.Copy', None),
    ('Hub/EquipmentView.xaml', 'name', 'DetailClear', 'Equipment.Clear', None),
    ('Hub/EquipmentView.xaml', 'content', 'Найти улучшение в Smart Trade', 'Equipment.Trade', 1),
    ('Hub/EquipmentView.xaml', 'content', 'Открыть в крафте', 'Equipment.Craft', 1),
    ('Hub/EquipmentView.xaml', 'name', 'ToggleDetails', 'Equipment.Toggle', None),
    ('Hub/EquipmentView.xaml', 'after', 'ToggleDetails', 'Equipment.Slots', 'dock-right'),
    ('Hub/EquipmentView.xaml', 'hint-after', 'DetailTitle', 'Equipment.ItemImport', 'dock-top'),

    # ---- Calcs ----
    ('Hub/CalcsView.xaml', 'name', 'ContextControls', 'Calcs.Context', None),
    ('Hub/CalcsView.xaml', 'name', 'Summary', 'Calcs.Summary', None),
    ('Hub/CalcsView.xaml', 'name', 'Categories', 'Calcs.Categories', None),
    ('Hub/CalcsView.xaml', 'name', 'SearchBox', 'Calcs.Search', None),
    ('Hub/CalcsView.xaml', 'name', 'OriginalNames', 'Calcs.English', None),
    ('Hub/CalcsView.xaml', 'name', 'DetailedOnly', 'Calcs.Detailed', None),
    ('Hub/CalcsView.xaml', 'name', 'StatsList', 'Calcs.List', None),
    ('Hub/CalcsView.xaml', 'name', 'DetailPanel', 'Calcs.Breakdown', None),
    ('Hub/CalcsView.xaml', 'name', 'Diagnostics', 'Calcs.Diagnostics', None),
    ('Hub/CalcsView.xaml', 'content', 'Экспорт…', 'Calcs.Export', 1),
    ('Hub/CalcsView.xaml', 'before', 'Экспорт…', 'Calcs.Toolbar', 'dock-right'),

    # ---- Passive tree ----
    ('Hub/HubTreeView.xaml', 'name', 'SpecPicker', 'PassiveTree.Spec', None),
    ('Hub/HubTreeView.xaml', 'name', 'SearchBox', 'PassiveTree.Search', None),
    ('Hub/HubTreeView.xaml', 'content', 'Найти', 'PassiveTree.Find', 1),
    ('Hub/HubTreeView.xaml', 'name', 'WeaponMode', 'PassiveTree.WeaponSet', None),
    ('Hub/HubTreeView.xaml', 'content', 'Сбросить дерево', 'PassiveTree.Reset', 1),
    ('Hub/HubTreeView.xaml', 'content', 'Вписать', 'PassiveTree.Fit', 1),
    ('Hub/HubTreeView.xaml', 'name', 'CountText', 'PassiveTree.Count', None),
    ('Hub/HubTreeView.xaml', 'name', 'TreeSurface', 'PassiveTree.Canvas', None),
    ('Hub/HubTreeView.xaml', 'after', 'SearchBox', 'PassiveTree.Search', None),
    ('Hub/HubTreeView.xaml', 'after', 'WeaponMode', 'PassiveTree.WeaponSet', None),
    ('Hub/HubTreeView.xaml', 'after', 'Вписать', 'PassiveTree.Navigation', 1),

    # ---- Passive / attribute optimizer ----
    ('Hub/OptimizerView.xaml', 'name', 'ToolKind', 'Optimizer.Tool', None),
    ('Hub/OptimizerView.xaml', 'name', 'Objective', 'Optimizer.Objective', None),
    ('Hub/OptimizerView.xaml', 'name', 'PointBudget', 'Optimizer.Points', None),
    ('Hub/OptimizerView.xaml', 'name', 'CandidateLimit', 'Optimizer.Limit', None),
    ('Hub/OptimizerView.xaml', 'name', 'TimeBudget', 'Optimizer.Time', None),
    ('Hub/OptimizerView.xaml', 'name', 'PassiveMode', 'Optimizer.PassiveMode', None),
    ('Hub/OptimizerView.xaml', 'content', 'Рассчитать', 'Optimizer.Run', 1),
    ('Hub/OptimizerView.xaml', 'header', 'Ограничения и веса', 'Optimizer.Constraints', None),
    ('Hub/OptimizerView.xaml', 'name', 'MinAttributes', 'Optimizer.MinAttributes', None),
    ('Hub/OptimizerView.xaml', 'name', 'Weights', 'Optimizer.Weights', None),
    ('Hub/OptimizerView.xaml', 'name', 'ItemText', 'Optimizer.ItemText', None),
    ('Hub/OptimizerView.xaml', 'name', 'NodeText', 'Optimizer.NodeText', None),
    ('Hub/OptimizerView.xaml', 'name', 'SavedBuild', 'Optimizer.SavedBuild', None),
    ('Hub/OptimizerView.xaml', 'name', 'Candidates', 'Optimizer.Candidates', None),
    ('Hub/OptimizerView.xaml', 'name', 'ApplyButton', 'Optimizer.Apply', None),
    ('Hub/OptimizerView.xaml', 'content', 'На дереве', 'Optimizer.OnTree', 1),
    ('Hub/OptimizerView.xaml', 'name', 'Details', 'Optimizer.Details', None),
    ('Hub/OptimizerView.xaml', 'label', 'Инструмент', 'Optimizer.Tool', None),
    ('Hub/OptimizerView.xaml', 'label', 'Цель', 'Optimizer.Objective', None),
    ('Hub/OptimizerView.xaml', 'label', 'Бюджет очков', 'Optimizer.Points', None),
    ('Hub/OptimizerView.xaml', 'label', 'Лимит расчётов', 'Optimizer.Limit', None),
    ('Hub/OptimizerView.xaml', 'label', 'Бюджет времени, с', 'Optimizer.Time', None),
    ('Hub/OptimizerView.xaml', 'label', 'Очки дерева', 'Optimizer.PassiveMode', None),
    ('Hub/OptimizerView.xaml', 'label', 'Сила / Ловк. / Инт.', 'Optimizer.MinAttributes', None),
    ('Hub/OptimizerView.xaml', 'label', 'Веса DPS / EHP / атр.', 'Optimizer.Weights', None),
    ('Hub/OptimizerView.xaml', 'label', 'Кандидаты', 'Optimizer.Candidates', None),

    # ---- Smart Trade ----
    ('Hub/SmartTradeView.xaml', 'name', 'League', 'Trade.League', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Slot', 'Trade.Slot', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Objective', 'Trade.Objective', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Budget', 'Trade.Budget', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Resistance', 'Trade.Resistance', None),
    ('Hub/SmartTradeView.xaml', 'name', 'KeepEhp', 'Trade.KeepEhp', None),
    ('Hub/SmartTradeView.xaml', 'header', 'Расширенные фильтры', 'Trade.Advanced', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Mode', 'Trade.Mode', None),
    ('Hub/SmartTradeView.xaml', 'name', 'ItemLevel', 'Trade.ItemLevel', None),
    ('Hub/SmartTradeView.xaml', 'name', 'WeightsField', 'Trade.Weights', None),
    ('Hub/SmartTradeView.xaml', 'content', 'Подготовить фильтры', 'Trade.Prepare', 1),
    ('Hub/SmartTradeView.xaml', 'content', 'PoE 2 Trade ↗', 'Trade.OpenTrade', 1),
    ('Hub/SmartTradeView.xaml', 'name', 'Filters', 'Trade.Filters', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Recent', 'Trade.Recent', None),
    ('Hub/SmartTradeView.xaml', 'name', 'ItemText', 'Trade.ItemText', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Price', 'Trade.Price', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Currency', 'Trade.Currency', None),
    ('Hub/SmartTradeView.xaml', 'content', 'Из буфера', 'Trade.FromClipboard', 1),
    ('Hub/SmartTradeView.xaml', 'content', 'В очередь', 'Trade.Queue', 1),
    ('Hub/SmartTradeView.xaml', 'name', 'Library', 'Trade.Library', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Rate', 'Trade.Rate', None),
    ('Hub/SmartTradeView.xaml', 'content', 'Рассчитать / продолжить', 'Trade.Calculate', 1),
    ('Hub/SmartTradeView.xaml', 'name', 'Sort', 'Trade.Sort', None),
    ('Hub/SmartTradeView.xaml', 'name', 'ShowRejected', 'Trade.Rejected', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Results', 'Trade.Results', None),
    ('Hub/SmartTradeView.xaml', 'name', 'ComparisonList', 'Trade.Comparison', None),
    ('Hub/SmartTradeView.xaml', 'name', 'Apply', 'Trade.Apply', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Лига', 'Trade.League', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Слот экипировки', 'Trade.Slot', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Цель поиска', 'Trade.Objective', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Макс. цена, Divine', 'Trade.Budget', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Мин. сопротивления, %', 'Trade.Resistance', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Режим поиска', 'Trade.Mode', None),
    ('Hub/SmartTradeView.xaml', 'label', 'База предмета', 'Trade.BaseType', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Мин. ilvl', 'Trade.ItemLevel', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Веса: DPS · EHP · здоровье · щит · сопротивления · макс. удар · цена', 'Trade.Weights', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Добавить найденный предмет', 'Trade.ItemText', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Локальная библиотека', 'Trade.Library', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Divine за 1 единицу выбранной валюты', 'Trade.Rate', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Результаты', 'Trade.Results', None),
    ('Hub/SmartTradeView.xaml', 'label', 'Сравнение с текущим предметом', 'Trade.Comparison', None),
    ('Hub/SmartTradeView.xaml', 'hint', 'Лига', 'Trade.Hint', None),

    # ---- Gear optimizer ----
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'League', 'Gear.League', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Budget', 'Gear.Budget', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Reserve', 'Gear.Reserve', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'RateValue', 'Gear.Rate', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Objective', 'Gear.Objective', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'TargetValue', 'Gear.Target', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Weights', 'Gear.Weights', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Mode', 'Gear.Mode', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'header', 'Дополнительные параметры поиска', 'Gear.Advanced', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'KeepSkill', 'Gear.KeepSkill', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'RuleLines', 'Gear.Rules', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Required', 'Gear.Required', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Slots', 'Gear.Slots', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'content', 'Предмет из буфера', 'Gear.AddClipboard', 1),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'content', 'Из Smart Trade', 'Gear.FromTrade', 1),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'content', 'Из наборов предметов', 'Gear.FromSets', 1),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Candidates', 'Gear.Candidates', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Find', 'Gear.Find', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Plans', 'Gear.Plans', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Priorities', 'Gear.Priorities', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Curve', 'Gear.Curve', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Comparison', 'Gear.Comparison', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Shop', 'Gear.Shop', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'SaveSet', 'Gear.SaveSet', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Apply', 'Gear.Apply', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Steps', 'Gear.Steps', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'Reoptimize', 'Gear.Reoptimize', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'name', 'History', 'Gear.History', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Бюджет, Divine', 'Gear.Budget', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Резерв, Divine', 'Gear.Reserve', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Курс: валюта и цена в Divine (общий со Smart Trade, 24 ч)', 'Gear.Rate', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Цель', 'Gear.Objective', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Режим поиска', 'Gear.Mode', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Макс. расчётов', 'Gear.Advanced', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Ограничения', 'Gear.Rules', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Обязательный текст предмета («Amulet: название»)', 'Gear.Required', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Макс. замен', 'Gear.MaxReplacements', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Слоты', 'Gear.Slots', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Кандидаты', 'Gear.Candidates', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Варианты', 'Gear.Plans', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Анализ слотов', 'Gear.Priorities', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Бюджет → лучший найденный результат', 'Gear.Curve', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'Сравнение', 'Gear.Comparison', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'План покупок', 'Gear.Steps', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'label', 'История', 'Gear.History', None),
    ('Hub/GearOptimizer/GearOptimizerView.xaml', 'hint', 'Лига', 'Gear.Hint', None),

    # ---- Advisor ----
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'Mode', 'Advisor.Mode', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'RunButton', 'Advisor.Run', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'Sections', 'Advisor.Sections', None),
    ('Hub/Advisor/AdvisorView.xaml', 'header', 'Ваши цели', 'Advisor.Goals', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'DpsMetric', 'Advisor.DpsMetric', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'GoalDps', 'Advisor.GoalDps', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'GoalEhp', 'Advisor.GoalEhp', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'GoalResist', 'Advisor.GoalResist', None),
    ('Hub/Advisor/AdvisorView.xaml', 'header', 'Жёсткие ограничения', 'Advisor.Constraints', None),
    ('Hub/Advisor/AdvisorView.xaml', 'header', 'Что можно менять', 'Advisor.Changes', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'FreePoints', 'Advisor.FreePoints', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'MaxRespec', 'Advisor.MaxRespec', None),
    ('Hub/Advisor/AdvisorView.xaml', 'header', 'Экипировка для подбора', 'Advisor.Gear', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'Budget', 'Advisor.Budget', None),
    ('Hub/Advisor/AdvisorView.xaml', 'header', 'Свой боевой сценарий', 'Advisor.Scenario', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'ScenarioBoss', 'Advisor.Boss', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'Rows', 'Advisor.Rows', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'Detail', 'Advisor.Detail', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'KeepCopy', 'Advisor.KeepCopy', None),
    ('Hub/Advisor/AdvisorView.xaml', 'name', 'StaleText', 'Advisor.Stale', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Метрика урона', 'Advisor.DpsMetric', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'EHP ≥', 'Advisor.GoalEhp', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Любой удар ≥', 'Advisor.GoalMaxHit', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Шанс попадания, %', 'Advisor.GoalHit', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Веса: урон · защита · ресурсы · требования', 'Advisor.Weights', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Свободные очки', 'Advisor.FreePoints', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Перераспределить ≤', 'Advisor.MaxRespec', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Гнёзд поддержки', 'Advisor.Sockets', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Не трогать узлы (номера через запятую)', 'Advisor.Locks', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Бюджет, Divine', 'Advisor.Budget', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Противник', 'Advisor.Boss', None),
    ('Hub/Advisor/AdvisorView.xaml', 'label', 'Выключить настройки (имена через запятую)', 'Advisor.ScenarioOff', None),
    ('Hub/Advisor/AdvisorView.xaml', 'hint', 'Пустое поле — цели нет', 'Advisor.Hint', None),

    # ---- Craft ----
    ('Hub/HubCraftView.xaml', 'name', 'ClassPicker', 'Craft.Class', None),
    ('Hub/HubCraftView.xaml', 'name', 'VariantPicker', 'Craft.Base', None),
    ('Hub/HubCraftView.xaml', 'name', 'ItemLevelBox', 'Craft.ItemLevel', None),
    ('Hub/HubCraftView.xaml', 'content', 'Новый предмет', 'Craft.New', 1),
    ('Hub/HubCraftView.xaml', 'name', 'AffixList', 'Craft.Item', None),
    ('Hub/HubCraftView.xaml', 'content', 'Отменить', 'Craft.Undo', 1),
    ('Hub/HubCraftView.xaml', 'name', 'CurrencyPicker', 'Craft.Currency', None),
    ('Hub/HubCraftView.xaml', 'name', 'OmenPicker', 'Craft.Omen', None),
    ('Hub/HubCraftView.xaml', 'content', 'Применить', 'Craft.Apply', 1),
    ('Hub/HubCraftView.xaml', 'content', 'Шанс следующего шага', 'Craft.Chance', 1),
    ('Hub/HubCraftView.xaml', 'name', 'ActionStatus', 'Craft.ActionStatus', None),
    ('Hub/HubCraftView.xaml', 'name', 'HistoryList', 'Craft.History', None),
    ('Hub/HubCraftView.xaml', 'name', 'TargetSearch', 'Craft.TargetSearch', None),
    ('Hub/HubCraftView.xaml', 'name', 'TargetPoolList', 'Craft.Pool', None),
    ('Hub/HubCraftView.xaml', 'content', 'Добавить цель', 'Craft.AddTarget', 1),
    ('Hub/HubCraftView.xaml', 'content', 'Установить виртуальный мод', 'Craft.Virtual', 1),
    ('Hub/HubCraftView.xaml', 'name', 'TargetList', 'Craft.Targets', None),
    ('Hub/HubCraftView.xaml', 'name', 'RoutePicker', 'Craft.Route', None),
    ('Hub/HubCraftView.xaml', 'name', 'CostBox', 'Craft.Costs', None),
    ('Hub/HubCraftView.xaml', 'name', 'TrialsBox', 'Craft.Trials', None),
    ('Hub/HubCraftView.xaml', 'name', 'BudgetBox', 'Craft.Budget', None),
    ('Hub/HubCraftView.xaml', 'content', 'Рассчитать', 'Craft.Run', 1),
    ('Hub/HubCraftView.xaml', 'content', 'Сравнить маршруты', 'Craft.CompareRoutes', 1),
    ('Hub/HubCraftView.xaml', 'name', 'McResultText', 'Craft.Result', None),
    ('Hub/HubCraftView.xaml', 'name', 'SlotChoice', 'Craft.Slot', None),
    ('Hub/HubCraftView.xaml', 'name', 'MetricChoice', 'Craft.Metric', None),
    ('Hub/HubCraftView.xaml', 'content', 'Сравнить', 'Craft.ComparePob', 1),
    ('Hub/HubCraftView.xaml', 'content', 'Подобрать базу и мод', 'Craft.Suggest', 1),
    ('Hub/HubCraftView.xaml', 'content', 'Крафт или покупка', 'Craft.CraftOrBuy', 1),
    ('Hub/HubCraftView.xaml', 'content', 'В библиотеку', 'Craft.ToLibrary', 1),
    ('Hub/HubCraftView.xaml', 'content', 'В оптимизатор', 'Craft.ToOptimizer', 1),
    ('Hub/HubCraftView.xaml', 'name', 'ComparisonText', 'Craft.Comparison', None),
    ('Hub/HubCraftView.xaml', 'label', 'Класс предмета', 'Craft.Class', None),
    ('Hub/HubCraftView.xaml', 'label', 'База', 'Craft.Base', None),
    ('Hub/HubCraftView.xaml', 'label', 'Уровень', 'Craft.ItemLevel', None),
    ('Hub/HubCraftView.xaml', 'label', 'Симулятор', 'Craft.Currency', None),
    ('Hub/HubCraftView.xaml', 'label', 'Сессия', 'Craft.Session', None),
    ('Hub/HubCraftView.xaml', 'label', 'Модификаторы и цели', 'Craft.Pool', None),
    ('Hub/HubCraftView.xaml', 'label', 'Маршрут и риск бюджета', 'Craft.Route', None),
    ('Hub/HubCraftView.xaml', 'label', 'Попытки', 'Craft.Trials', None),
    ('Hub/HubCraftView.xaml', 'label', 'Seed', 'Craft.Seed', None),
    ('Hub/HubCraftView.xaml', 'label', 'Бюджет, Divine', 'Craft.Budget', None),
    ('Hub/HubCraftView.xaml', 'label', 'Примерка на текущем билде', 'Craft.ComparePob', None),
    ('Hub/HubCraftView.xaml', 'hint', 'Класс предмета', 'Craft.Hint', None),

    # ---- Economy, farm, catalogue ----
    ('Hub/HubEconomyView.xaml', 'name', 'LeaguePicker', 'Economy.League', None),
    ('Hub/HubEconomyView.xaml', 'content', 'Обновить', 'Economy.Refresh', 1),
    ('Hub/HubEconomyView.xaml', 'name', 'DivineText', 'Economy.Rates', None),
    ('Hub/HubEconomyView.xaml', 'name', 'TopList', 'Economy.Top', None),
    ('Hub/HubEconomyView.xaml', 'name', 'CategoryList', 'Economy.Categories', None),
    ('Hub/HubEconomyView.xaml', 'label', 'Курсы и обзор рынка', 'Economy.Rates', None),
    ('Hub/HubEconomyView.xaml', 'label', 'ТОП ВАЛЮТ', 'Economy.Top', None),
    ('Hub/HubEconomyView.xaml', 'label', 'КАТЕГОРИИ РЫНКА', 'Economy.Categories', None),
    ('Hub/HubFarmView.xaml', 'name', 'LeaguePicker', 'Farm.League', None),
    ('Hub/HubFarmView.xaml', 'content', 'Загрузить цены', 'Farm.Load', 1),
    ('Hub/HubFarmView.xaml', 'name', 'MechanicsList', 'Farm.Mechanics', None),
    ('Hub/HubFarmView.xaml', 'name', 'RewardsList', 'Farm.Rewards', None),
    ('Hub/HubFarmView.xaml', 'name', 'StrategyList', 'Farm.Strategies', None),
    ('Hub/HubFarmView.xaml', 'content', 'Пересчитать', 'Farm.Recalculate', 1),
    ('Hub/HubFarmView.xaml', 'label', 'РЕЙТИНГ МЕХАНИК', 'Farm.Mechanics', None),
    ('Hub/HubFarmView.xaml', 'label', 'ТОП НАГРАДЫ', 'Farm.Rewards', None),
    ('Hub/HubFarmView.xaml', 'label', 'СТРАТЕГИИ · СЦЕНАРИЙ', 'Farm.Strategies', None),
    ('Hub/HubCatalogView.xaml', 'name', 'SearchBox', 'Catalog.Search', None),
    ('Hub/HubCatalogView.xaml', 'name', 'ClassFilter', 'Catalog.Class', None),
    ('Hub/HubCatalogView.xaml', 'name', 'BuildList', 'Catalog.List', None),
    ('Hub/HubCatalogView.xaml', 'label', 'ПОИСК', 'Catalog.Search', None),
    ('Hub/HubCatalogView.xaml', 'label', 'ИЗБРАННОЕ', 'Catalog.List', None),

    # ---- Updates and diagnostics ----
    ('Controls/UpdatesView.xaml', 'name', 'CurrentVersion', 'Updates.Current', None),
    ('Controls/UpdatesView.xaml', 'name', 'UpstreamVersion', 'Updates.Upstream', None),
    ('Controls/UpdatesView.xaml', 'name', 'Components', 'Updates.Components', None),
    ('Controls/UpdatesView.xaml', 'name', 'StableChannel', 'Updates.Channel', None),
    ('Controls/UpdatesView.xaml', 'content', 'Проверить релизы PoB2', 'Updates.Check', 1),
    ('Controls/UpdatesView.xaml', 'name', 'UpstreamFiles', 'Updates.Files', None),
    ('Controls/UpdatesView.xaml', 'content', 'Скачать для проверки', 'Updates.Download', 1),
    ('Controls/UpdatesView.xaml', 'name', 'Versions', 'Updates.Versions', None),
    ('Controls/UpdatesView.xaml', 'content', 'Выбрать на следующий запуск', 'Updates.Select', 1),
    ('Controls/UpdatesView.xaml', 'content', 'Вернуть предыдущий комплект', 'Updates.Rollback', 1),
    ('Controls/UpdatesView.xaml', 'content', 'Импортировать Runtime ZIP', 'Updates.ImportZip', 1),
    ('Controls/UpdatesView.xaml', 'name', 'Backups', 'Updates.Backups', None),
    ('Controls/UpdatesView.xaml', 'content', 'Сохранить резервную копию', 'Updates.Backup', 1),
    ('Controls/UpdatesView.xaml', 'content', 'Установить приложение из ZIP', 'Updates.InstallApp', 1),
    ('Controls/UpdatesView.xaml', 'name', 'History', 'Updates.History', None),
    ('Controls/UpdatesView.xaml', 'label', 'Текущий Runtime', 'Updates.Current', None),
    ('Controls/UpdatesView.xaml', 'label', 'Новый Runtime', 'Updates.Upstream', None),
    ('Controls/UpdatesView.xaml', 'label', 'Компоненты приложения', 'Updates.Components', None),
    ('Controls/UpdatesView.xaml', 'label', 'Канал обновлений', 'Updates.Channel', None),
    ('Controls/UpdatesView.xaml', 'label', 'Порядок установки', 'Updates.Order', None),
    ('Controls/UpdatesView.xaml', 'label', 'Проверка и загрузка', 'Updates.Check', None),
    ('Controls/UpdatesView.xaml', 'label', 'Установленные комплекты', 'Updates.Versions', None),
    ('Controls/UpdatesView.xaml', 'label', 'Резервные копии', 'Updates.Backups', None),
    ('Controls/UpdatesView.xaml', 'label', 'Приложение', 'Updates.InstallApp', None),
    ('Controls/UpdatesView.xaml', 'label', 'История обновлений', 'Updates.History', None),
    ('Controls/DiagnosticsView.xaml', 'content', 'Открыть результаты…', 'Diagnostics.Open', 1),
    ('Controls/DiagnosticsView.xaml', 'name', 'ExportButton', 'Diagnostics.Export', None),
    ('Controls/DiagnosticsView.xaml', 'name', 'TotalText', 'Diagnostics.Summary', None),
    ('Controls/DiagnosticsView.xaml', 'name', 'Checks', 'Diagnostics.Checks', None),
    ('Controls/DiagnosticsView.xaml', 'name', 'OpenLogButton', 'Diagnostics.Log', None),
    ('Controls/DiagnosticsView.xaml', 'name', 'StateRows', 'Diagnostics.State', None),
    ('Controls/DiagnosticsView.xaml', 'label', 'Проверка приложения', 'Diagnostics.Open', None),
    ('Controls/DiagnosticsView.xaml', 'label', 'Заблокировано / пропущено', 'Diagnostics.Statuses', None),
    ('Controls/DiagnosticsView.xaml', 'label', 'Выбранная проверка', 'Diagnostics.Checks', None),
    ('Controls/DiagnosticsView.xaml', 'label', 'Состояние приложения', 'Diagnostics.State', None),
]


def element_span(text, attr_pos):
    """Start and end (exclusive) of the start tag that contains attr_pos."""
    start = text.rfind('<', 0, attr_pos)
    end = text.find('>', attr_pos) + 1
    return start, end


def nth(text, pattern, n):
    found = [m for m in re.finditer(pattern, text)]
    return found[n - 1] if len(found) >= n else None


def add_attribute(text, m, ident):
    start, end = element_span(text, m.start())
    tag = text[start:end]
    if 'help:Help.Anchor=' in tag:
        return text, False
    return text[:m.end()] + f' help:Help.Anchor="{ident}"' + text[m.end():], True


def element_end(text, start):
    """End (exclusive) of the whole element starting at start: a self-closing tag or its closing tag."""
    tag_end = text.find('>', start)
    if text[tag_end - 1] == '/':
        return tag_end + 1
    name = re.match(r'<([\w:.]+)', text[start:]).group(1)
    depth, pos = 0, start
    pattern = re.compile(r'<(/?)' + re.escape(name) + r'\b[^>]*?(/?)>')
    for m in pattern.finditer(text, start):
        if m.group(1) == '/':
            depth -= 1
        elif m.group(2) != '/':
            depth += 1
        if depth == 0:
            return m.end()
    raise ValueError('unclosed ' + name)


def apply(text, kind, match, ident, extra):
    if kind == 'uid':
        m = re.search(r'Uid="' + re.escape(match) + '"', text)
        return add_attribute(text, m, ident) if m else (text, None)
    if kind in ('name', 'content', 'header'):
        attr = {'name': 'x:Name', 'content': 'Content', 'header': 'Header'}[kind]
        m = nth(text, attr + '="' + re.escape(match) + '"', extra or 1)
        return add_attribute(text, m, ident) if m else (text, None)
    if kind == 'label':
        pattern = r'<TextBlock\b(?=[^>]*\bText="' + re.escape(match) + r'")[^>]*?/>'
        m = nth(text, pattern, extra or 1)
        if not m:
            already = (re.search(r'<Run Text="' + re.escape(match) + r'"/><InlineUIContainer', text) or
                       re.search(r'<help:LabelWithHelp Text="' + re.escape(match) + r'"', text))
            return text, (False if already else None)
        tag = m.group(0)
        if 'x:Name=' in tag:
            raise ValueError(f'label {match} has x:Name; its text is set in code')
        attrs = re.sub(r'\s*\bText="' + re.escape(match) + '"', '', tag[len('<TextBlock'):-2]).rstrip()
        # UI layout correction: the caption and its «?» are one LabelWithHelp (the icon stays beside the first line).
        attrs = re.sub(r'Style=', 'TextStyle=', attrs)
        new = f'<help:LabelWithHelp Text="{match}" Topic="{ident}"{attrs}/>'
        return text[:m.start()] + new + text[m.end():], True
    if kind in ('after', 'before'):
        m = nth(text, r'(?:Content|x:Name)="' + re.escape(match) + '"', extra if isinstance(extra, int) else 1)
        if not m:
            return text, None
        start, _ = element_span(text, m.start())
        end = element_end(text, start)
        dock = ' DockPanel.Dock="Right"' if extra == 'dock-right' else ''
        icon = f'<help:HelpIcon Topic="{ident}"{dock} Margin="8,0,0,0"/>'
        probe = text[end:end + 200] if kind == 'after' else text[max(0, start - 200):start]
        if f'Topic="{ident}"' in probe:
            return text, False
        line_start = text.rfind('\n', 0, start) + 1
        indent = re.match(r'\s*', text[line_start:start]).group(0)
        if kind == 'after':
            return text[:end] + '\n' + indent + icon + text[end:], True
        return text[:line_start] + indent + icon + '\n' + text[line_start:], True
    if kind in ('hint', 'hint-after'):
        if f'<help:LearningHint Topic="{ident}"' in text:
            return text, False
        if kind == 'hint':
            m = re.search(r'<TextBlock\b(?=[^>]*\bText="' + re.escape(match) + r')', text)
            if not m:
                m = re.search(r'<Run Text="' + re.escape(match), text)
                if m:
                    m = re.compile(r'<TextBlock\b').search(text, text.rfind('<TextBlock', 0, m.start()))
        else:
            m = re.search(r'x:Name="' + re.escape(match) + '"', text)
        if not m:
            return text, None
        start = m.start() if kind == 'hint' else element_span(text, m.start())[0]
        line_start = text.rfind('\n', 0, start) + 1
        indent = re.match(r'\s*', text[line_start:start]).group(0)
        dock = ' DockPanel.Dock="Top"' if extra == 'dock-top' else ''
        hint = f'<help:LearningHint Topic="{ident}"{dock}/>'
        if kind == 'hint':
            return text[:line_start] + indent + hint + '\n' + text[line_start:], True
        end = element_end(text, start)
        return text[:end] + '\n' + indent + hint + text[end:], True
    raise ValueError(kind)


def main():
    root = pathlib.Path(sys.argv[1])
    check = '--check' in sys.argv
    missing, changed = [], 0
    files = {}
    for file, kind, match, ident, extra in MAP:
        path = root / file
        if path not in files:
            raw = path.read_bytes()
            files[path] = [raw.decode('utf-8-sig'), raw.startswith(b'\xef\xbb\xbf'), b'\r\n' in raw]
        text = files[path][0]
        new, result = apply(text, kind, match, ident, extra)
        if result is None:
            missing.append(f'{file}: {kind} {match!r} -> {ident}')
        elif result:
            changed += 1
        files[path][0] = new
    for path, (text, bom, crlf) in files.items():
        if 'help:' in text and HELP_NS not in text:
            text = re.sub(r'(<(?:UserControl|Window)\b[^>]*?xmlns:x="[^"]+")', r'\1\n             ' + HELP_NS, text, count=1)
        if not check:
            data = text.replace('\r\n', '\n')
            if crlf:
                data = data.replace('\n', '\r\n')
            path.write_bytes((b'\xef\xbb\xbf' if bom else b'') + data.encode('utf-8'))
    print(f'edits applied: {changed}')
    for line in missing:
        print('NOT FOUND', line)
    return 1 if missing else 0


if __name__ == '__main__':
    sys.exit(main())
