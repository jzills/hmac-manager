import SigningContentAccessor from "./signing-content-accessor";
import SigningContentBuilder from "./signing-content-builder";

export default class SigningContentBuilderAccessor extends SigningContentBuilder {
    private readonly signingContentAccessor: SigningContentAccessor;

    constructor(signingContentAccessor: SigningContentAccessor) {
        super();
        this.signingContentAccessor = signingContentAccessor;
    }

    createBuilder = () => new SigningContentBuilderAccessor(this.signingContentAccessor);

    build = async () => {
        const signingContent = await this.signingContentAccessor(this.context);
        if (typeof signingContent !== "string" || signingContent.trim().length === 0) {
            // The signature of nothing covers nothing, so it would fit any request.
            throw new Error("The signingContentAccessor returned no signing content.");
        }

        return signingContent;
    }
}