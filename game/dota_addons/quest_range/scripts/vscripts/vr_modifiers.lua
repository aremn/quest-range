modifier_qr_manual = class({})
function modifier_qr_manual:IsHidden() return true end
function modifier_qr_manual:IsPurgable() return false end
function modifier_qr_manual:RemoveOnDeath() return false end
function modifier_qr_manual:DeclareFunctions() return { MODIFIER_PROPERTY_DISABLE_AUTOATTACK } end
function modifier_qr_manual:GetDisableAutoAttack() return 1 end

modifier_qr_bar = class({})
function modifier_qr_bar:IsHidden() return true end
function modifier_qr_bar:IsPurgable() return false end
function modifier_qr_bar:IsDebuff() return false end
function modifier_qr_bar:CheckState() return { [MODIFIER_STATE_NO_HEALTH_BAR] = true } end
