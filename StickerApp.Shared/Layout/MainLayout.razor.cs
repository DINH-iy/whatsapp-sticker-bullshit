using Microsoft.JSInterop;

namespace StickerApp.Shared.Layout;

public partial class MainLayout
{
    private bool languageReady;

    protected override void OnInitialized() => L.Changed += LanguageChanged;
    private void LanguageChanged() => _ = InvokeAsync(StateHasChanged);
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if(!firstRender)return;
        try{await using var language=await JS.InvokeAsync<IJSObjectReference>("import","./_content/StickerApp.Shared/js/ui/language.js");L.Set(await language.InvokeAsync<string>("read"));}
        catch(JSException){}
        finally{languageReady=true;StateHasChanged();}
    }

    public void Dispose() => L.Changed -= LanguageChanged;
}
