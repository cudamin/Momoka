-- Momoka 修改（2026-12-16）。本文件属于修改后的 uosc，按 LGPL-2.1 提供。
local Element = require('elements/Element')

-- MOMOKA[speed] 与集成模式共用范围。按起点计算总位移，避免快速反向时依赖异步观察值。
local min_speed, max_speed = 0.1, 20
---@alias Dragging { start_x: number; start_speed: number; center: number; speed: number; release: function; }

---@class Speed : Element
local Speed = class(Element)

---@param props? ElementProps
function Speed:new(props) return Class.new(self, props) --[[@as Speed]] end
function Speed:init(props)
	Element.init(self, 'speed', props)

	self.width = 0
	self.height = 0
	self.notches = 10
	self.notch_every = 0.1
	---@type number
	self.notch_spacing = nil
	---@type number
	self.font_size = nil
	---@type Dragging|nil
	self.dragging = nil
end

function Speed:get_visibility()
	return Elements:maybe('timeline', 'get_is_hovered') and -1 or Element.get_visibility(self)
end

function Speed:on_coordinates()
	self.height, self.width = self.by - self.ay, self.bx - self.ax
	self.notch_spacing = self.width / (self.notches + 1)
	self.font_size = round(self.height * 0.48 * options.font_scale)
end
function Speed:on_options() self:on_coordinates() end

local function stepped_speed(start, steps)
	local step = options.speed_step
	local speed = options.speed_step_is_factor and start * step ^ steps or start + step * steps
	return round(clamp(min_speed, speed, max_speed) * 1000000) / 1000000
end

function Speed:handle_cursor_down()
	if self.dragging or not self.notch_spacing or self.notch_spacing <= 0 then return end
	self:tween_stop() -- Stop and cleanup possible ongoing animations
	local speed = mp.get_property_native('speed', state.speed)
	self.dragging = {
		start_x = cursor.x,
		start_speed = speed,
		center = speed,
		speed = speed,
		release = cursor:on('primary_up', function() self:handle_cursor_up() end),
	}
	request_render()
end

function Speed:on_global_mouse_move()
	local drag = self.dragging
	if not drag then return end
	-- 刻度连续跟手，实际速度按整格变化。半格时往拖动方向进一档，保留 1.25 等起始值的零头。
	local distance = (drag.start_x - cursor.x) / self.notch_spacing
	drag.center = stepped_speed(drag.start_speed, distance)
	local steps = round(math.abs(distance) + 1e-9) * (distance < 0 and -1 or 1)
	local speed = stepped_speed(drag.start_speed, steps)
	if speed ~= drag.speed and mp.set_property_native('speed', speed) then
		drag.speed = speed
	end
end

function Speed:handle_cursor_up()
	if not self.dragging then return end
	self.dragging.release()
	self.dragging = nil
	request_render()
end

function Speed:on_global_mouse_leave() self:handle_cursor_up() end

function Speed:destroy()
	self:handle_cursor_up()
	Element.destroy(self)
end

function Speed:handle_wheel(direction)
	if self.dragging or not cursor:collides_with(self) then return end
	local speed = mp.get_property_native('speed', state.speed)
	mp.set_property_native('speed', stepped_speed(speed, direction))
end

function Speed:render()
	local visibility = self:get_visibility()
	local opacity = self.dragging and 1 or visibility

	if opacity <= 0 then return end

	cursor:zone('primary_down', self, function() self:handle_cursor_down() end)
	-- MOMOKA[speed] 拖出尺面时也能右键复位，滚轮不穿透到音量或时间轴。
	local hitbox = self.dragging and display or self
	cursor:zone('secondary_click', hitbox, function()
		if not self.dragging and not cursor:collides_with(self) then return end
		self:handle_cursor_up()
		mp.set_property_native('speed', 1)
	end)
	cursor:zone('wheel_down', hitbox, function() self:handle_wheel(-1) end)
	cursor:zone('wheel_up', hitbox, function() self:handle_wheel(1) end)

	local ass = assdraw.ass_new()

	-- Background
	ass:rect(self.ax, self.ay, self.bx, self.by, {
		color = bg, radius = state.radius, opacity = opacity * config.opacity.timeline,
	})

	-- Coordinates
	local ax, ay = self.ax, self.ay
	local bx, by = self.bx, ay + self.height
	local half_width = (self.width / 2)
	local half_x = ax + half_width

	-- Notches
	local center = (self.dragging and self.dragging.center or state.speed) / self.notch_every
	local nearest_notch = round(center)
	local nearest_notch_x = half_x + (nearest_notch - center) * self.notch_spacing
	local guide_size = math.floor(self.height / 7.5)
	local notch_by = by - guide_size
	local notch_ay_big = ay + round(self.font_size * 1.1)
	local notch_ay_medium = notch_ay_big + ((notch_by - notch_ay_big) * 0.2)
	local notch_ay_small = notch_ay_big + ((notch_by - notch_ay_big) * 0.4)
	local from_to_index = math.floor(self.notches / 2)

	for i = -from_to_index, from_to_index do
		local notch = nearest_notch + i
		local notch_speed = notch * self.notch_every

		if notch_speed >= min_speed and notch_speed <= max_speed then
			local notch_x = nearest_notch_x + (i * self.notch_spacing)
			local notch_thickness = 1
			local notch_ay = notch_ay_small
			if notch % 10 == 0 then
				notch_ay = notch_ay_big
				notch_thickness = 1.5
			elseif notch % 5 == 0 then
				notch_ay = notch_ay_medium
			end

			ass:rect(notch_x - notch_thickness, notch_ay, notch_x + notch_thickness, notch_by, {
				color = fg,
				border = 1,
				border_color = bg,
				opacity = math.min(1.2 - (math.abs((notch_x - ax - half_width) / half_width)), 1) * opacity,
			})
		end
	end

	-- Center guide
	ass:new_event()
	ass:append('{\\rDefault\\an7\\blur0\\bord1\\shad0\\1c&H' .. fg .. '\\3c&H' .. bg .. '}')
	ass:opacity(opacity)
	ass:pos(0, 0)
	ass:draw_start()
	ass:move_to(half_x, by - 2 - guide_size)
	ass:line_to(half_x + guide_size, by - 2)
	ass:line_to(half_x - guide_size, by - 2)
	ass:draw_stop()

	-- Speed value
	local speed = self.dragging and self.dragging.speed or state.speed
	local speed_text = (round(speed * 100) / 100) .. 'x'
	ass:txt(half_x, ay + (notch_ay_big - ay) / 2, 5, speed_text, {
		size = self.font_size,
		color = bgt,
		border = options.text_border * state.scale,
		border_color = bg,
		opacity = opacity,
	})

	return ass
end

return Speed
