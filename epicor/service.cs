// Service (epicor/service.cs): what the service Functions (Request, Convert, SaveBaq, RunBaq) share. tpHosted runs one
// API request (epicor/api.cs, JSON text in, JSON text out) as the caller: the live catalog is the Epicor EF model seen
// from the caller's company and user, BAQs load through BAQ Designer (its security applies), and nothing is saved.
// Needs: tpLink (the core, from GetTranspose), tpLiveCatalog (epicor/catalog.cs), tpEpicorHost. Exposes tpHosted(requestText).
var tpHosted = new Func<string, string>(requestText => {
    var context = new JObject { ["company"] = Session.CompanyID, ["user"] = Session.UserID, ["plant"] = Session.PlantID };
    using (var db = Ice.Services.ContextFactory.CreateContext<Erp.ErpContext>())
        // The database's name, for three-part names (docs/CATALOG.md, database): a property of the connection; runs nothing.
        return tpLink.hosted(requestText, tpLiveCatalog(db.Model, Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(db.Database).Database ?? "", context), tpEpicorHost(context));
});
