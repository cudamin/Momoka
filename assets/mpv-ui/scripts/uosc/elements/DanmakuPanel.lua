-- Momoka 新增（2026-12-08），修改（2026-12-14）。本文件属于修改后的 uosc，按 LGPL-2.1 提供。
-- MOMOKA[danmaku-panel] 视频内弹幕设置；菜单、输入、焦点与关闭行为共用章节菜单。
local Menu = require('elements/Menu')
local DanmakuPanel = {}
DanmakuPanel.__index = DanmakuPanel

local ROOT = 'momoka-danmaku'
local function text(value) return type(value) == 'string' and value or '' end
local function row(title, value, hint)
	return {title = title, value = value, hint = hint, keep_open = true}
end
local function submenu(id, title, items, hint)
	return {id = ROOT .. '-' .. id, title = title, items = items, hint = hint, keep_open = true, search_style = 'disabled'}
end
local function limited_text(value, maximum)
	value = text(value):gsub('[%z\1-\31\127]', ' '):gsub('\194[\128-\159]', '')
	local count, output = 0, {}
	for _, char in utf8_iter(value) do
		count = count + (#char == 4 and 2 or 1)
		if count > maximum then break end
		output[#output + 1] = char
	end
	return table.concat(output)
end
-- 首播日期三格：年必填，月、日可留空或成对填写；都空返回空串，格式不对返回 nil。
local function air_date(draft)
	local year, month, day = text(draft.year), text(draft.month), text(draft.day)
	if year == '' then return month == '' and day == '' and '' or nil end
	if not year:match('^%d%d%d%d$') then return nil end
	if month == '' and day == '' then return year end
	if month == '' or day == '' or not month:match('^%d%d?$') or not day:match('^%d%d?$') then return nil end
	return year .. '-' .. (#month == 1 and '0' or '') .. month .. '-' .. (#day == 1 and '0' or '') .. day
end
-- MOMOKA[danmaku-status] 状态占整行。按章节菜单实际留白量宽，窗口缩放时重排；
-- 详情行可用方向键逐行阅读，回车返回。不要猜宿主状态格式或在 UTF-8 字符中间截断。
local function layout_status(item, menu, width)
	local font = {size = menu.font_size}
	local available = width - menu.item_indent - menu.item_pad_right - menu.item_padding - menu.item_icon_width
	local limit = math.max(menu.font_size, math.min(20 * menu.font_size, available) - text_width('…', font))
	local lines, start, size = {}, 1, 0
	for index, char in utf8_iter(item.status) do
		local advance = text_width(char, font)
		if size + advance > limit and index > start then
			lines[#lines + 1] = row(item.status:sub(start, index - 1), {action = 'back'})
			start, size = index, 0
		end
		size = size + advance
	end
	lines[#lines + 1] = row(item.status:sub(start), {action = 'back'})
	item.items, item.ass_safe_title = lines, nil
	item.title = lines[1].title .. (#lines > 1 and '…' or '')
end

function DanmakuPanel:new()
	local path = mp.get_property_native('path')
	local active = type(path) == 'string' and path ~= '' and mp.get_property_native('idle-active', true) == false
	local panel = setmetatable({context = '', retired = {}, retired_order = {}, drafts = {},
		serial = active and 1 or 0, file_active = active, invalid_results = {}}, self)
	for _, event in ipairs({'start-file', 'end-file', 'shutdown'}) do
		mp.register_event(event, function()
			panel:reset(false)
			panel.file_active = event == 'start-file'
			if event == 'start-file' then panel.serial = panel.serial + 1 end
		end)
	end
	mp.register_event('file-loaded', function() panel.serial = math.max(panel.serial, 1); panel.file_active = true end)
	return panel
end

function DanmakuPanel:retire(context)
	if context == '' or self.retired[context] then return end
	self.retired[context] = true
	self.retired_order[#self.retired_order + 1] = context
	if #self.retired_order > 32 then self.retired[table.remove(self.retired_order, 1)] = nil end
end

function DanmakuPanel:send(action, values)
	if self.context == '' or not self.state or self.state.available ~= true then return end
	local payload = {context = self.context, action = action}
	for key, value in pairs(values or {}) do payload[key] = value end
	momoka_notify('momoka-danmaku-panel', utils.format_json(payload))
end

function DanmakuPanel:reset(notify)
	if notify then self:send('close') end
	self:retire(self.context)
	local menu = self.menu
	self.context, self.state, self.menu, self.drafts, self.invalid_results, self.pending_search = '', nil, nil, {}, {}, nil
	if menu and Menu:is_open('danmaku') == menu then menu:close(true) end
	self:restore_ime()
end

function DanmakuPanel:restore_ime()
	if self.ime_before ~= nil then mp.set_property_bool('input-ime', self.ime_before); self.ime_before = nil end
end

function DanmakuPanel:sync_ime()
	if self.ime_before ~= nil and self.menu then
		mp.set_property_bool('input-ime', self.menu.current.search ~= nil or self.ime_before)
	end
end

function DanmakuPanel:set_state(json)
	if type(json) ~= 'string' or #json > 2097152 then return end
	local value = utils.parse_json(json)
	if type(value) ~= 'table' or type(value.context) ~= 'string' or #value.context > 256 then return end
	if value.available ~= true then
		if value.context == self.context then self:reset(false) end
		return
	end
	if not self.file_active or type(value.serial) ~= 'number' or value.serial < 1 or value.serial ~= self.serial then return end
	if value.context == '' or self.retired[value.context] then return end
	if type(value.preferences) ~= 'table' or type(value.defaults) ~= 'table' or type(value.sources) ~= 'table' then return end
	if self.invalid_results[value.resultId] then value.resultId, value.results, value.busy = '', {}, false end
	if value.open == true then
		if value.context ~= self.context then
			self:reset(false)
			self.context = value.context
			for source = 0, 1 do
				self.drafts[source] = {title = text(value.defaults.title), episode = text(value.defaults.episode),
					season = text(value.defaults.season), year = '', month = '', day = '',
					tmdb = text(value.defaults.tmdb), mode = text(value.defaults.tmdb) ~= '' and 'tmdb' or 'title'}
			end
		end
		self.state = value
		if self.menu and Menu:is_open('danmaku') == self.menu then self:update(); return end
		local context = self.context
		self.ime_before = mp.get_property_bool('input-ime', false)
		self.menu = Menu:open(self:build(), function(event)
			if self.context == context then self:handle(event) end
		end)
		-- Palette submenus are initialized before they receive focus. Keep the IME scoped
		-- to the active editor and restore the value observed when this panel opened.
		local activate = self.menu.activate_menu
		self.menu.activate_menu = function(menu, id)
			activate(menu, id)
			self:sync_ime()
			-- 鼠标按下时预览面板已在光标下，滚动会改变这次点击的目标。
			if menu.current.choices and not menu.mouse_nav then self:focus_choice() end
		end
		self:sync_ime()
	elseif value.context == self.context and self.menu and Menu:is_open('danmaku') == self.menu then
		self.state = value
		self:update()
		-- 同一来源的新搜索有独立的结果编号。旧结果的字体或状态推送不能抢走焦点。
		local pending = self.pending_search
		if pending and value.resultSource == pending.source and text(value.resultId) ~= ''
			and value.resultId ~= pending.previous and (not pending.id or pending.id == value.resultId) then
			if value.busy then pending.id = value.resultId; return end
			local source = ROOT .. '-source-' .. pending.source
			self.pending_search = nil
			local results = self.menu:get_menu(source .. '-results')
			if results and self.menu.current.id == source then
				self.menu:activate_menu(results.id)
				self.menu:select_index(1)
				results.fling = nil
				self.menu:set_scroll_to(0)
			end
		end
	end
end

function DanmakuPanel:update()
	local menu = self.menu
	if not menu or Menu:is_open('danmaku') ~= menu then return end
	menu:update(self:build())
	self:sync_ime()
end

function DanmakuPanel:focus_choice()
	local index = self.menu:get_first_active_index()
	if index then
		self.menu:select_index(index)
		if not self.menu.mouse_nav then
			self.menu.current.fling = nil
			self.menu:scroll_to_index(index, nil, true)
		end
	end
end

function DanmakuPanel:toggle(key, title)
	local value = self.state.preferences[key] == true
	local item = row(title, {action = 'set', key = key, value = not value}, value and '开启' or '关闭')
	item.active = value
	return item
end

function DanmakuPanel:choices(key, title, choices, current)
	if current == nil then current = key == 'sourceMode' and self.state.sourceMode or self.state.preferences[key] end
	local items, hint = {}, nil
	for _, choice in ipairs(choices) do
		local item = row(choice[2], {action = 'set', key = key, value = choice[1]})
		item.active = current == choice[1]
		if item.active then hint = choice[2] end
		items[#items + 1] = item
	end
	local item = submenu(key, title, items, hint)
	item.choices = true
	return item
end

function DanmakuPanel:numbers(key, title, minimum, maximum, step, suffix, decimals)
	local choices = {}
	-- 保留从集成模式或偏好导入的非整档数值，选新档位前就能看到准确的当前值。
	local current = self.state.preferences[key]
	-- 滑块的 0.1 步长可能留下浮点尾数。只在构建菜单时合并到同一速度档，不改宿主偏好。
	if key == 'speed' and type(current) == 'number' then
		local preset = round(current * 10) / 10
		if math.abs(preset - current) < 1e-6 then current = preset end
	end
	local function add(number) choices[#choices + 1] = {number, tostring(number) .. (suffix or '')} end
	for index = 0, math.floor((maximum - minimum) / step + 0.5) do
		local number = tonumber(string.format('%.' .. (decimals or 0) .. 'f', minimum + step * index))
		if index > 0 and type(current) == 'number' and current > choices[#choices][1] and current < number then add(current) end
		add(number)
	end
	return self:choices(key, title, choices, current)
end

function DanmakuPanel:editor(id, title, value, maximum, source, key)
	local item = submenu(id, title, {row('应用', {action = 'edit', source = source, key = key, maximum = maximum})},
		value ~= '' and value or '留空')
	item.search_style, item.search_debounce, item.on_search = 'palette', 'submit', 'callback'
	item.search_suggestion = value
	-- 这一栏是数字/日期编辑器，不是搜索：不画放大镜，输入内容与光标贴左 —— 2026-12-08 用户报
	-- 「搜索和数字的位置反了」，改动落在 Menu.lua 的 MOMOKA[danmaku-editor]。
	item.search_icon, item.search_align = false, 'left'
	return item
end

function DanmakuPanel:source_menu(source)
	local id, draft, settings = source.id, self.drafts[source.id], self.state
	if not draft then return nil end
	local prefix = 'source-' .. tostring(id)
	local search = row(settings.busy and '正在处理…' or '搜索弹幕', {action = 'search', source = id}, text(source.title))
	search.selectable, search.bold = settings.busy ~= true, true
	local items = {search}
	local results = {}
	if settings.resultSource == id and text(settings.resultId) ~= '' then
		for index, result in ipairs(type(settings.results) == 'table' and settings.results or {}) do
			local item = row(text(result.title), {action = 'load', resultId = settings.resultId, index = index}, text(result.hint))
			item.selectable = settings.busy ~= true
			results[#results + 1] = item
		end
	end
	if #results > 0 then
		items[#items + 1] = submenu(prefix .. '-results', '搜索结果', results, #results .. ' 项 · 选择加载')
	end
	-- 不可选的 separator 行只有分隔线，不能让进行中的搜索提示随之消失。
	items[#items + 1] = {separator = true, selectable = false}
	if id == 0 then
		local modes = {}
		for _, mode in ipairs({{'title', '片名匹配'}, {'tmdb', 'TMDB ID 匹配'}}) do
			local item = row(mode[2], {action = 'mode', source = id, value = mode[1]})
			item.active = draft.mode == mode[1]
			modes[#modes + 1] = item
		end
		items[#items + 1] = submenu(prefix .. '-mode', '匹配方式', modes, draft.mode == 'tmdb' and 'TMDB ID' or '片名')
	end
	if id == 0 and draft.mode == 'tmdb' then
		items[#items + 1] = self:editor(prefix .. '-tmdb', 'TMDB ID', draft.tmdb, 10, id, 'tmdb')
	else
		items[#items + 1] = self:editor(prefix .. '-title', '作品名称', draft.title, 120, id, 'title')
	end
	if settings.defaults.isMovie ~= true then
		items[#items + 1] = self:editor(prefix .. '-episode', '集数', draft.episode, 6, id, 'episode')
		if id == 1 then items[#items + 1] = self:editor(prefix .. '-season', '季数', draft.season, 2, id, 'season') end
	end
	if id == 1 then
		items[#items + 1] = self:editor(prefix .. '-year', '首播年', draft.year, 4, id, 'year')
		items[#items + 1] = self:editor(prefix .. '-month', '首播月', draft.month, 2, id, 'month')
		items[#items + 1] = self:editor(prefix .. '-day', '首播日', draft.day, 2, id, 'day')
		local auto_date = text(settings.defaults.airDate)
		if auto_date ~= '' then items[#items + 1] = row('自动填充首播日期', {action = 'autofill', source = id}, auto_date) end
	end
	return submenu(prefix, '手动匹配 · ' .. text(source.title), items, #results > 0 and #results .. ' 项' or nil)
end

function DanmakuPanel:build()
	local settings, preferences = self.state, self.state.preferences
	local items = {self:toggle('show', '显示弹幕')}
	if text(settings.status) ~= '' then
		local status = submenu('status', '', {})
		status.status, status.layout_status = settings.status, layout_status
		items[#items + 1] = status
	end
	items[#items].separator = true
	if preferences.show == true then
		items[#items + 1] = self:numbers('fontSize', '字号', 20, 64, 2)
		items[#items + 1] = self:numbers('opacity', '不透明度', 10, 100, 5, '%')
		items[#items + 1] = self:numbers('speed', '滚动速度', 0.5, 2, 0.1, '×', 1)
		items[#items + 1] = self:numbers('area', '显示区域', 25, 100, 25, '%')
		local appearance = {self:toggle('scaleWithWindow', '弹幕随窗口缩放'), self:toggle('avoidSubtitles', '防挡字幕'),
			self:choices('densityMode', '弹幕密度', {{0, '正常'}, {1, '较多'}, {2, '重叠'}})}
		if preferences.densityMode ~= 2 then appearance[#appearance + 1] = self:toggle('preventOverlap', '智能防挡弹幕') end
		appearance[#appearance + 1] = self:toggle('speedSyncPlayback', '跟随播放倍速')
		local fonts, seen = {}, {}
		for _, name in ipairs(itable_join({text(preferences.fontFamily)}, type(settings.fonts) == 'table' and settings.fonts or {})) do
			if type(name) == 'string' and name ~= '' and not seen[name] then fonts[#fonts + 1], seen[name] = {name, name}, true end
		end
		appearance[#appearance + 1] = self:choices('fontFamily', '弹幕字体', fonts)
		appearance[#appearance + 1] = self:toggle('bold', '粗体')
		appearance[#appearance + 1] = self:choices('borderStyle', '描边类型', {{0, '描边'}, {1, '重墨'}, {2, '45° 投影'}})
		appearance[#appearance + 1] = self:numbers('density', '同屏弹幕上限', 10, 100, 10)
		appearance[#appearance + 1] = row('恢复默认外观', {action = 'restore'})
		items[#items + 1] = submenu('appearance', '更多外观设置', appearance)
		items[#items + 1] = submenu('filters', '类型与屏蔽', {self:toggle('scroll', '滚动弹幕'), self:toggle('top', '顶部弹幕'),
			self:toggle('bottom', '底部弹幕'), self:toggle('color', '彩色弹幕'), self:toggle('deduplicate', '合并 10 秒内重复弹幕'),
			self:editor('blockedWords', '屏蔽词（逗号分隔）', text(preferences.blockedWords), 4000, nil, 'blockedWords')})
		items[#items].separator = true
	end
	local modes = {}
	for _, mode in ipairs(type(settings.sourceModes) == 'table' and settings.sourceModes or {}) do modes[#modes + 1] = {mode.id, text(mode.title)} end
	if #modes > 0 then items[#items + 1] = self:choices('sourceMode', '自动匹配来源', modes) end
	for _, source in ipairs(settings.sources) do
		local item = self:source_menu(source)
		if item then items[#items + 1] = item end
	end
	items[#items].separator = true
	items[#items + 1] = row('关闭', {action = 'close'})
	return {id = ROOT, type = 'danmaku', title = '弹幕设置', items = items, search_style = 'disabled', keep_open = true}
end

function DanmakuPanel:apply_editor(menu_id, query)
	local menu = self.menu and self.menu:get_menu(menu_id)
	local action = menu and menu.items[1] and menu.items[1].value
	if type(action) ~= 'table' or action.action ~= 'edit' then return end
	local value = limited_text(query, action.maximum)
	if action.source ~= nil then
		local draft = self.drafts[action.source]
		if not draft then return end
		draft[action.key] = value
		self:cancel_search(action.source)
	else
		self.state.preferences[action.key] = value
		self:send('set', {key = action.key, value = value})
	end
	local parent_id = menu.parent_menu and menu.parent_menu.id
	self:update()
	if parent_id then self.menu:activate_menu(parent_id) end
end

function DanmakuPanel:cancel_search(source)
	self.pending_search = nil
	if text(self.state.resultId) ~= '' then self.invalid_results[self.state.resultId] = true end
	self.state.busy, self.state.results, self.state.resultId = false, {}, ''
	self:send('cancelSearch', {source = source})
end

function DanmakuPanel:handle(event)
	if event.type == 'close' then
		self:send('close')
		self:retire(self.context)
		self.context, self.state, self.menu, self.drafts, self.invalid_results, self.pending_search = '', nil, nil, {}, {}, nil
		self:restore_ime()
	elseif event.type == 'back' then
		self:reset(true)
	elseif event.type == 'search' then
		self:apply_editor(event.menu_id, event.query)
	elseif event.type == 'activate' and type(event.value) == 'table' then
		local action = event.value
		if action.action == 'set' then
			if action.key == 'sourceMode' then self.state.sourceMode = action.value else self.state.preferences[action.key] = action.value end
			self:send('set', {key = action.key, value = action.value})
			self:update()
			if self.menu.current.choices then self:focus_choice() end
		elseif action.action == 'mode' and self.drafts[action.source] then
			self.drafts[action.source].mode = action.value
			self:cancel_search(action.source)
			self:update()
		elseif action.action == 'edit' then
			local menu = self.menu:get_menu(event.menu_id)
			self:apply_editor(event.menu_id, menu and menu.search and menu.search.query or '')
		elseif action.action == 'autofill' and self.drafts[action.source] then
			local draft = self.drafts[action.source]
			local value = text(self.state.defaults and self.state.defaults.airDate)
			local year, month, day = value:match('^(%d%d%d%d)%-(%d%d)%-(%d%d)$')
			if not year then year, month, day = value:match('^(%d%d%d%d)$'), '', '' end
			if not year then
				mp.commandv('show-text', '当前条目没有可用的首播日期，请手动填写。', 3000)
				return
			end
			draft.year, draft.month, draft.day = year, month or '', day or ''
			for _, key in ipairs({'year', 'month', 'day'}) do
				self.menu:search_query_replace(draft[key], ROOT .. '-source-' .. action.source .. '-' .. key)
			end
			self:cancel_search(action.source)
			self:update()
		elseif action.action == 'search' and not self.state.busy then
			local draft = self.drafts[action.source]
			if draft then
				if action.source == 0 and draft.mode == 'tmdb' and (not draft.tmdb:match('^%d+$') or (tonumber(draft.tmdb) or 0) < 1) then
					mp.commandv('show-text', '请输入有效的 TMDB 正整数编号。', 3000)
					return
				end
				local date = air_date(draft)
				if date == nil then
					mp.commandv('show-text', '首播日期请填写四位年份；月、日可留空或成对填写。', 3000)
					return
				end
				local movie = self.state.defaults.isMovie == true
				self.pending_search = {source = action.source, previous = self.state.resultId}
				self:send('search', {source = action.source, title = draft.title, episode = not movie and draft.episode or '',
					season = not movie and draft.season or '', airDate = date,
					matchMode = action.source == 0 and draft.mode or 'title',
					tmdb = action.source == 0 and draft.mode == 'tmdb' and draft.tmdb or ''})
			end
		elseif action.action == 'load' and not self.state.busy and action.resultId == self.state.resultId then
			self:send('load', {resultId = action.resultId, index = action.index})
		elseif action.action == 'back' then self.menu:back()
		elseif action.action == 'restore' then self:send('restore')
		elseif action.action == 'close' then self:reset(true) end
	end
end

return DanmakuPanel
