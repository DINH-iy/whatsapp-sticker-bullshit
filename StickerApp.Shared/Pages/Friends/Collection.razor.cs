using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using StickerApp.Core;

namespace StickerApp.Shared.Pages.Friends;

public partial class Collection
{
    [Parameter] public Guid CollectionId { get; set; }
    private IJSObjectReference? module;
    private GroupCollectionDetail? detail;
    private bool busy,confirmDelete;
    private GroupSticker? reactFor;
    private string customEmoji="";
    private string error="",progress="";
    private Dictionary<Guid,string> previews=[];
    private readonly HashSet<Guid> revealed=[];
    private static readonly string[] emojiChoices=["🔥","❤️","😂","👍","😮","💀"];
    protected override async Task OnAfterRenderInteropAsync(bool firstRender)
    {
        if(StickerApp.Core.FriendsFeature.UnderMaintenance)return;
        if(!firstRender)return;module=await JS.InvokeAsync<IJSObjectReference>("import","./_content/StickerApp.Shared/js/friends/friends.js");await Refresh();
    }
    protected override Task OnParametersSetAsync()=>module is null?Task.CompletedTask:Refresh();
    private async Task Run(Func<Task> action)
    {
        busy=true;error="";StateHasChanged();
        try {await action();}catch(Exception exception){error=exception.Message.Split('\n')[0];}finally{busy=false;StateHasChanged();}
    }
    private Task Refresh()=>Run(async()=>
    {
        progress="Loading collection…";detail=await module!.InvokeAsync<GroupCollectionDetail>("collection",CollectionId.ToString());
        await module!.InvokeVoidAsync("clearPreviews");previews.Clear();
        foreach(var sticker in detail.Stickers)try{previews[sticker.Id]=await module!.InvokeAsync<string>("collectionPreview",CollectionId.ToString(),sticker.Id.ToString());}catch(JSException){}
    });
    private Task Edit()=>Run(async()=>
    {
        if(detail is null)return;progress="Opening a private working copy…";
        var connection=await module!.InvokeAsync<Friends.Connection>("connection");
        await using var reference=await module!.InvokeAsync<IJSStreamReference>("collectionDownload",CollectionId.ToString(),detail.Collection.Revision);
        await using var stream=await reference.OpenReadStreamAsync(PackArchive.MaxArchiveBytes);
        var id=await Store.ImportPackAsync(stream,forcePrivate:true,preserveSourceIds:true);
        await Store.LinkCollectionAsync(id,new(connection.ServerUrl,CollectionId,detail.Collection.Revision));
        Navigation.NavigateTo($"packs/{id}");
    });
    private Task React(Guid sticker,string emoji)=>Run(async()=>
    {
        progress="Saving reaction…";await module!.InvokeVoidAsync("react",CollectionId.ToString(),sticker.ToString(),emoji);reactFor=null;customEmoji="";
        detail=await module!.InvokeAsync<GroupCollectionDetail>("collection",CollectionId.ToString());
    });
    private Task Delete()=>Run(async()=>{await module!.InvokeVoidAsync("removeCollection",CollectionId.ToString());Navigation.NavigateTo("friends");});
    private void OpenReact(GroupSticker sticker){error="";customEmoji="";reactFor=sticker;}
    private void CloseReact(){reactFor=null;customEmoji="";}
    private void Reveal(Guid id){if(!revealed.Remove(id))revealed.Add(id);}
    protected override async ValueTask DisposeInteropAsync(){if(module is not null)try{await module!.InvokeVoidAsync("clearPreviews");await module.DisposeAsync();}catch(JSDisconnectedException){}}
}
