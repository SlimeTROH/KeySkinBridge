-- The bundled unlit shader premultiplies a sprite's RGB and accepts separate
-- blend factors. Keep V's Image, sprite selection, alpha, and draw order.
do
    local names={SCREEN_MODULES}
    local previousInit,previousRetry,previousFinish=Init,OnRetry,OnFinish
    local unity,material
    local images={}

    local function restoreImage(item)
        if item and not item.masked and not item.image:Equals(nil) then
            item.image.material=item.original
        end
    end

    local function restore()
        for _,item in pairs(images) do restoreImage(item) end
        images={}
        if material then unity.Object.Destroy(material);material=nil end
    end

    local function loadMaterial()
        local shader=unity.Resources.Load('live2d/cubism/shaders/unlit',typeof(unity.Shader))
        assert(shader and not shader:Equals(nil),'screen material unavailable')
        material=unity.Material(shader)
        -- Unity BlendMode.OneMinusDstColor / OneMinusDstAlpha and One.
        material:SetFloat('_SrcColor',4)
        material:SetFloat('_DstColor',1)
        material:SetFloat('_SrcAlpha',8)
        material:SetFloat('_DstAlpha',1)
    end

    local function mount()
        xlua.load_assembly('UnityEngine.CoreModule')
        xlua.load_assembly('UnityEngine.UI')
        unity=CS.UnityEngine
        for _,name in ipairs(names) do
            local module=Module:Find(name)
            local image=module and module.image
            local item=images[name]
            if not item or item.image~=image then
                restoreImage(item)
                images[name]=nil
                if image and not image:Equals(nil) then
                    local host=image.gameObject
                    local masked=host:GetComponentInParent(typeof(unity.UI.Mask),true) or
                        host:GetComponentInParent(typeof(unity.UI.RectMask2D),true)
                    -- The unlit shader lacks the stencil and rectangle uniforms.
                    item={image=image,original=image.material,masked=masked~=nil}
                    images[name]=item
                    if item.masked then Game:Log('KeyBridge screen blend: clipped image '..name..' uses additive') end
                else
                    item=nil
                end
            end
            if item and not item.masked then
                if not material then loadMaterial() end
                image.material=material
            end
        end
    end

    local function apply()
        local ok,err=pcall(mount)
        if not ok then restore();Game:Log('KeyBridge screen blend: '..tostring(err)) end
    end

    function Init(...)
        restore()
        if previousInit then previousInit(...) end
        apply()
    end

    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        apply()
    end

    function OnFinish(...)
        restore()
        if previousFinish then return previousFinish(...) end
    end
end
