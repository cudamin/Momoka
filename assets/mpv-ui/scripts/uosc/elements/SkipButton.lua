-- Momoka 修改（2026-09-29、2026-10-07、2026-10-08、2026-11-02、2026-11-27、2026-12-28）。本文件属于修改后的 uosc，按 LGPL-2.1 提供。
local Element = require('elements/Element')

-- MOMOKA[skip-button] — 独占模式的「跳过片头/片尾」按钮。
--
-- 集成模式那颗按钮是 XAML 的 SkipButton（PlayerPage.xaml），由 PlayerViewModel.SkipOffered 驱动；
-- 独占模式画面在 mpv 自己的顶层窗口里，那颗 XAML 按钮不在屏上，于是宿主把这份 offer 经
-- momoka-skip-offer 推过来由本元件画：有文案＝立起一颗按钮，点它回推 momoka-skip-take，
-- 宿主 TakeSkip → AcceptSkip 跳到片段另一端。offer 站多久、什么时候收摊全由宿主的 SkipCoordinator 判
-- （15 秒、离开片段、暂停、换集都归它），本元件不自己计时 —— 宿主发一条空文案即收摊。
--
-- 位置在右下、控制条/时间轴上沿之上；只要 offer 在就常驻可见（min_visibility=1），不靠指针移动唤出
-- —— 与集成模式一致（片头那 15 秒里就算手没动，那颗按钮也得看得见）。curtain（≡ 菜单那种压暗
-- 全屏的模态）升起时，本元件 render_order(6) < curtain(999) 会自动让位。
--
-- MOMOKA[skip-keys] 2026-11-27：确认与关闭按键由宿主的可重绑目录统一决定。
-- 提示显隐时，宿主重推 momoka-shortcuts，提示键在出现时覆盖同键的普通动作、收起时恢复。
-- 本元件只管理画面与点击，不再另行借用 ENTER/KP_ENTER/DEL，避免固定键遮住自定义设置。

---@class SkipButton : Element
local SkipButton = class(Element)

function SkipButton:new() return Class.new(self) --[[@as SkipButton]] end
function SkipButton:init()
	Element.init(self, 'skip_button', {render_order = 6})
	self.caption = nil
	-- 别在这里读 state.scale：元件在 set_scale 之前构造，那时它还是 nil。真正的字号在 layout 里算。
	self.font_size = 0
end

-- 宿主推来的一次 offer：非空文案＝立起按钮，空＝收摊。
function SkipButton:set_offer(caption)
	self.caption = (caption and caption ~= '') and caption or nil
	-- offer 在就常驻可见（不靠指针唤出）；不在就交回代理，min_visibility 归零、按钮消失。
	self.min_visibility = self.caption and 1 or 0
	self:layout()
	request_render()
end

function SkipButton:on_display() self:layout() end

-- MOMOKA[skip-button] 与集成模式的单行按钮同尺。state.scale 已含 DPI 和全屏 / 最大化系数。
local target, inset, row_gap, rail_gap = 40, 20, 12, 8

-- 窗口高度不足时沿用集成的 ChromeReveal.RailPlacement，不依赖提示、音量或鼠标显隐。
-- 控制行上方额外留一格空隙，保持与集成模式放大文字时的余量一致。
function SkipButton:place_rail(available, size, height)
	local scale = state.scale
	local gap = round(rail_gap * scale)
	local room = available - round(target * scale) - round(row_gap * scale) - 2 * gap
	local minimum = size * 2 + 1
	height = math.min(height, math.max(minimum, room))
	local top = math.max(0, math.min(round((available - height) / 2), room - height))
	local clearance = size + gap
	local travel = math.max(room - minimum, size * 2 / 0.8 - available)
	return top, height, round(clamp(0, clearance - travel, clearance))
end

function SkipButton:layout()
	if not self.caption then self:reset_proximity() return end

	local scale = state.scale or 1
	-- ASS 字号换算与标题栏一致，绘制与测量使用同一组几何值。
	self.font_size = round(14 / 0.75 * scale)
	self.glyph = round(14 * scale)
	self.pad_x, self.gap = round(14 * scale), round(8 * scale)
	local caption_w = text_width(self.caption, {size = self.font_size, bold = true})
	local width = self.pad_x * 2 + self.glyph + self.gap + caption_w
	local height = round(target * scale)
	local anchor_top = Elements:v('controls', 'ay') or Elements:v('timeline', 'ay')
	if not anchor_top or anchor_top <= 0 then anchor_top = display.height - round(96 * scale) end
	local rail = options.volume == 'right' and Elements.volume
	local bx = display.width - round(inset * scale)
	if rail and rail.bx > 0 then bx = rail.bx - (rail.skip_offset or 0) end
	local by = anchor_top - round(row_gap * scale)
	self:set_coordinates(round(bx - width), round(by - height), round(bx), round(by))
end

function SkipButton:render()
	if not self.caption or self.bx <= self.ax then return end
	local visibility = self:get_visibility()
	if visibility <= 0 then return end

	-- 命中区照 Button 那一套：点击押到下一拍发，免得在事件派发中途改动元件栈引出竞态。
	cursor:zone('primary_click', self, function()
		mp.add_timeout(0.01, function() momoka_notify('momoka-skip-take', '') end)
	end)

	local scale = state.scale or 1
	local is_hover = self.proximity_raw <= 0
	local ass = assdraw.ass_new()

	-- 底：悬停实一档、平时半透；圆角与描边跟 uosc 一贯（半径 state.radius，描边取前景色）。
	ass:rect(self.ax, self.ay, self.bx, self.by, {
		color = bg,
		radius = state.radius,
		opacity = visibility * (is_hover and 0.95 or 0.75),
		border = round(math.max(1, scale)),
		border_color = fg,
	})

	local cy = round((self.ay + self.by) / 2)
	local icon_x = self.ax + self.pad_x + self.glyph / 2
	ass:icon(icon_x, cy, self.font_size, 'skip_next', {color = fg, opacity = visibility})
	local text_x = icon_x + self.glyph / 2 + self.gap
	ass:txt(text_x, cy, 4, self.caption, {size = self.font_size, bold = true, color = fg, opacity = visibility})

	return ass
end

return SkipButton
